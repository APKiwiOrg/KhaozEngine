#include "prefab_walk.hpp"

#include "map_text.hpp"
#include "prefab_walk_record.hpp"
#include "water_block.hpp"

#include <algorithm>
#include <cassert>
#include <charconv>
#include <new>
#include <stdexcept>
#include <utility>
#include <variant>

namespace khaoz::worlddata::map {

prefab_path prefab_path::at(std::string_view list, std::size_t index) const noexcept {
    assert(count_ < items_.size());
    auto result = *this;
    result.items_[result.count_++] = {list, index};
    return result;
}

prefab_path prefab_path::field(std::string_view name, std::string_view member) const noexcept {
    auto result = *this;
    result.field_ = name;
    result.member_ = member;
    return result;
}

prefab_path_text prefab_path::text() const noexcept {
    prefab_path_text result;
    auto* next = result.bytes_.data();
    const auto append = [&](std::string_view value) { next = std::ranges::copy(value, next).out; };
    append(root_);
    for (std::size_t index = 0; index < count_; ++index) {
        append(items_[index].list);
        *next++ = '/';
        next = std::to_chars(next, result.bytes_.data() + result.bytes_.size(), items_[index].index).ptr;
    }
    append(field_);
    append(member_);
    result.size_ = static_cast<std::size_t>(next - result.bytes_.data());
    return result;
}

namespace {

using namespace prefab_walk_detail;
using role = prefab_occurrence_role;

constexpr std::string_view binding_surface_path = "/value/supportBinding/surfaceId";
constexpr std::string_view binding_space_path = "/value/supportBinding/spaceId";

void surface(const walk& visit, prefab_path path, const prefab_surface& value) {
    if (value.paint_target_surface_id)
        visit.text(path.field("/paintTargetSurfaceId"), "Surface", *value.paint_target_surface_id, role::surface_text);
    if (value.indoor_span)
        visit.ref(path, "/indoorSpan/parentSpace", value.indoor_span->parent_space, true);
}

int corner_order(const corner_dependency& a, const corner_dependency& b) noexcept {
    if (a.z != b.z)
        return a.z < b.z ? -1 : 1;
    return a.x < b.x ? -1 : a.x > b.x ? 1 : 0;
}

void patch(const walk& visit, prefab_path path, const surface_patch_view& value) {
    visit.key(path, "/key", value.key);
    ordered(value.corner_dependencies, path, "/cornerDependencies", corner_order,
            [&](prefab_path item, const corner_dependency& row) { visit.key(item, "/owner/patch", row.owner); });
    ordered(
        value.records, path, "/records",
        [](const topology_record& a, const topology_record& b) { return ordinal_compare(a.id, b.id); },
        [&](prefab_path item, const topology_record& row) { visit.record(item, row); });
}

int patch_order(const surface_patch& a, const surface_patch& b) noexcept {
    return key_compare(a.data().key, b.data().key);
}

struct child_walker {
    const walk& visit;

    void operator()(const prefab_placement& value) const {
        if (!value.support_binding)
            return;
        const auto& binding = *value.support_binding;
        if (binding.kind == "Surface" && binding.surface_id)
            visit.text(prefab_path(binding_surface_path), "Surface", *binding.surface_id, role::surface_text);
        if (binding.kind == "Space" && binding.space_id)
            visit.text(prefab_path(binding_space_path), "Record", *binding.space_id, role::space_text, true);
    }

    void operator()(const prefab_marker& value) const {
        if (!value.support_binding)
            return;
        const auto& binding = *value.support_binding;
        if (binding.kind == "Surface")
            visit.text(prefab_path(binding_surface_path), "Surface", binding.id, role::surface_text);
        if (binding.kind == "Space")
            visit.text(prefab_path(binding_space_path), "Record", binding.id, role::space_text, true);
    }

    void operator()(const prefab_surface_child& value) const {
        surface(visit, prefab_path("/surface"), value.surface);
        ordered(std::span(value.patches), prefab_path{}, "/patches", patch_order,
                [&](prefab_path item, const surface_patch& row) { patch(visit, item, row.data()); });
    }

    void operator()(const prefab_record_child& value) const {
        visit.key(prefab_path{}, "/anchor", value.anchor);
        for (const auto& row : value.envelope.data().records)
            visit.record(prefab_path("/value"), row);
    }

    void operator()(const prefab_water_child& value) const {
        const auto& water = static_cast<const water_block&>(*value.water);
        for (const auto& body : water.bodies()) {
            visit.text(prefab_path("/value/medium"), "WaterMedium", body.medium, role::medium);
            in_order(body.covers, prefab_path("/value"), "/covers",
                     [&](prefab_path item, record_ref cover) { visit.ref(item, {}, cover); });
        }
    }

    void operator()(const std::string_view&) const noexcept {}
    void operator()(const prefab_medium_child&) const noexcept {}
    void operator()(const prefab_light&) const noexcept {}
    void operator()(const prefab_roof_link&) const noexcept {}
    void operator()(const prefab_roof_group&) const noexcept {}
};

std::optional<refusal> duplicate_support_patch(patch_key_view key) noexcept {
    refusal result(refusal_reason::identity_duplicate);
    result.patch(key).surface_id(key.surface_id).subject_kind("support resource patch");
    return result;
}

} // namespace

std::optional<refusal> walk_prefab_child(const prefab_child& child, prefab_occurrence_visitor visitor) noexcept {
    try {
        const walk visit{visitor};
        std::visit(child_walker{visit}, child.value);
        return std::nullopt;
    } catch (stopped& stop) {
        return std::move(stop.detail);
    } catch (const std::bad_variant_access&) {
        refusal error(refusal_reason::operation_kind_unsupported);
        error.child_key_kind(child.key.kind).child_key(child.key.key);
        return error;
    } catch (const std::bad_alloc&) {
        return refusal(refusal_reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(refusal_reason::out_of_memory);
    }
}

std::optional<refusal> walk_prefab_support(std::span<const prefab_surface> surfaces,
                                           std::span<const surface_patch> patches,
                                           const std::optional<record_ref>& space,
                                           prefab_occurrence_visitor visitor) noexcept {
    try {
        const walk visit{visitor};
        ordered(
            surfaces, prefab_path{}, "/surfaces",
            [](const prefab_surface& a, const prefab_surface& b) { return ordinal_compare(a.id, b.id); },
            [&](prefab_path item, const prefab_surface& row) { surface(visit, item, row); });
        std::optional<patch_key_view> previous;
        std::optional<patch_key_view> duplicate;
        ordered(patches, prefab_path{}, "/patches", patch_order, [&](prefab_path item, const surface_patch& row) {
            const auto& current = row.data();
            if (!duplicate && previous == current.key)
                duplicate = current.key;
            previous = current.key;
            patch(visit, item, current);
        });
        if (space)
            visit.ref(prefab_path{}, "/space", *space, true);
        if (duplicate)
            return duplicate_support_patch(*duplicate);
        return std::nullopt;
    } catch (stopped& stop) {
        return std::move(stop.detail);
    } catch (const std::bad_alloc&) {
        return refusal(refusal_reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(refusal_reason::out_of_memory);
    }
}

void walk_prefab_annotations(const prefab_child& child, prefab_annotation_visitor visitor) noexcept {
    const auto emit = [&](const prefab_reference& value) { visitor.visit(visitor.context, value); };
    if (const auto* light = std::get_if<prefab_light>(&child.value)) {
        if (light->owner)
            emit(*light->owner);
    } else if (const auto* roof = std::get_if<prefab_roof_link>(&child.value)) {
        emit(roof->roof);
        for (const auto& room : roof->rooms)
            emit(room);
        for (const auto& group : roof->groups)
            emit(group);
    } else if (const auto* group = std::get_if<prefab_roof_group>(&child.value)) {
        for (const auto& room : group->rooms)
            emit(room);
    }
}

} // namespace khaoz::worlddata::map
