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

namespace prefab_walk_detail {
namespace {

using role = prefab_occurrence_role;

constexpr std::string_view binding_surface_path = "/value/supportBinding/surfaceId";
constexpr std::string_view binding_space_path = "/value/supportBinding/spaceId";

int corner_order(const corner_dependency& a, const corner_dependency& b) noexcept {
    if (a.z != b.z)
        return a.z < b.z ? -1 : 1;
    return a.x < b.x ? -1 : a.x > b.x ? 1 : 0;
}

} // namespace

prefab_surface walk_surface(const walk& visit, prefab_path path, const prefab_surface& value) {
    auto paint = value.paint_target_surface_id;
    if (paint)
        paint = visit.text(path.field("/paintTargetSurfaceId"), "Surface", *paint, role::surface_text);
    std::optional<record_ref> parent;
    if (value.indoor_span)
        parent = visit.ref(path, "/indoorSpan/parentSpace", value.indoor_span->parent_space, true);
    prefab_surface mapped{};
    if (!visit.edit)
        return mapped;
    mapped = value;
    mapped.id = visit.own(mapped.id);
    mapped.frame.row_direction = visit.own(mapped.frame.row_direction);
    mapped.frame.datum = visit.own(mapped.frame.datum);
    mapped.role = visit.own(mapped.role);
    mapped.presence_policy = visit.own(mapped.presence_policy);
    mapped.semantic_sha256 = visit.own(mapped.semantic_sha256);
    mapped.paint_target_surface_id = paint;
    if (mapped.indoor_span && parent) {
        auto& indoor = *mapped.indoor_span;
        indoor.id = visit.own(indoor.id);
        indoor.parent_space = *parent;
        for (auto& tag : indoor.domain_tags)
            tag = visit.own(tag);
    }
    return mapped;
}

surface_patch_view walk_patch(const walk& visit, prefab_path path, surface_patch_view value) {
    value.key = visit.key(path, "/key", value.key);
    value.corner_dependencies = visit.sorted(value.corner_dependencies, path, "/cornerDependencies", corner_order,
                                             [&](prefab_path item, corner_dependency row) {
                                                 row.owner = visit.key(item, "/owner/patch", row.owner);
                                                 return row;
                                             });
    value.records = visit.sorted(
        value.records, path, "/records",
        [](const topology_record& a, const topology_record& b) { return ordinal_compare(a.id, b.id); },
        [&](prefab_path item, topology_record row) { return visit.record(item, row); });
    if (visit.edit) {
        auto& memory = visit.edit->memory;
        value.heights = memory.copy(value.heights);
        value.cells = memory.copy(value.cells);
        value.presence = memory.copy(value.presence);
        value.edge_subdivisions = memory.copy(value.edge_subdivisions);
    }
    return value;
}

int patch_order(const surface_patch& a, const surface_patch& b) noexcept {
    return key_compare(a.data().key, b.data().key);
}

void walk_binding(const walk& visit, prefab_placement_binding& binding) {
    binding.kind = visit.own(binding.kind);
    if (binding.surface_id) {
        binding.surface_id = binding.kind == "Surface" ? visit.text(prefab_path(binding_surface_path), "Surface",
                                                                    *binding.surface_id, role::surface_text)
                                                       : visit.own(*binding.surface_id);
    }
    if (binding.space_id) {
        binding.space_id = binding.kind == "Space" ? visit.text(prefab_path(binding_space_path), "Record",
                                                                *binding.space_id, role::space_text, true)
                                                   : visit.own(*binding.space_id);
    }
}

void walk_binding(const walk& visit, prefab_marker_binding& binding) {
    binding.kind = visit.own(binding.kind);
    if (binding.kind == "Surface")
        binding.id = visit.text(prefab_path(binding_surface_path), "Surface", binding.id, role::surface_text);
    else if (binding.kind == "Space")
        binding.id = visit.text(prefab_path(binding_space_path), "Record", binding.id, role::space_text, true);
    else
        binding.id = visit.own(binding.id);
}

water_body walk_water(const walk& visit, water_body value) {
    value.medium = visit.text(prefab_path("/value/medium"), "WaterMedium", value.medium, role::medium);
    value.covers = visit.list(value.covers, prefab_path("/value"), "/covers",
                              [&](prefab_path item, record_ref cover) { return visit.ref(item, {}, cover); });
    if (visit.edit) {
        value.id = visit.own(value.id);
        value.render_material = visit.own(value.render_material);
        value.domain = visit.edit->memory.copy(value.domain);
        if (value.display_name)
            value.display_name = visit.own(*value.display_name);
    }
    return value;
}

} // namespace prefab_walk_detail

namespace {

using namespace prefab_walk_detail;

struct child_walker {
    const walk& visit;

    void operator()(const prefab_placement& value) const {
        if (auto binding = value.support_binding)
            walk_binding(visit, *binding);
    }

    void operator()(const prefab_marker& value) const {
        if (auto binding = value.support_binding)
            walk_binding(visit, *binding);
    }

    void operator()(const prefab_surface_child& value) const {
        walk_surface(visit, prefab_path("/surface"), value.surface);
        ordered(std::span(value.patches), prefab_path{}, "/patches", patch_order,
                [&](prefab_path item, const surface_patch& row) { walk_patch(visit, item, row.data()); });
    }

    void operator()(const prefab_record_child& value) const {
        visit.key(prefab_path{}, "/anchor", value.anchor);
        for (const auto& row : value.envelope.data().records)
            visit.record(prefab_path("/value"), row);
    }

    void operator()(const prefab_water_child& value) const {
        const auto& water = static_cast<const water_block&>(*value.water);
        for (const auto& body : water.bodies())
            walk_water(visit, body);
    }
    void operator()(const std::string_view&) const noexcept {}
    void operator()(const prefab_medium_child&) const noexcept {}
    void operator()(const prefab_light&) const noexcept {}
    void operator()(const prefab_roof_link&) const noexcept {}
    void operator()(const prefab_roof_group&) const noexcept {}
};

template <typename Work> std::optional<refusal> walked(const Work& work) noexcept {
    try {
        return work();
    } catch (stopped& stop) {
        return std::move(stop.detail);
    } catch (const std::bad_alloc&) {
        return refusal(refusal_reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(refusal_reason::out_of_memory);
    } catch (const std::bad_variant_access&) {
        return refusal(refusal_reason::operation_kind_unsupported);
    }
}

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
    } catch (const std::bad_alloc&) {
        return refusal(refusal_reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(refusal_reason::out_of_memory);
    } catch (const std::bad_variant_access&) {
        refusal error(refusal_reason::operation_kind_unsupported);
        error.child_key_kind(child.key.kind).child_key(child.key.key);
        return error;
    }
}

std::optional<refusal> walk_prefab_support(std::span<const prefab_surface> surfaces,
                                           std::span<const surface_patch> patches,
                                           const std::optional<record_ref>& space,
                                           prefab_occurrence_visitor visitor) noexcept {
    return walked([&]() -> std::optional<refusal> {
        const walk visit{visitor};
        ordered(
            surfaces, prefab_path{}, "/surfaces",
            [](const prefab_surface& a, const prefab_surface& b) { return ordinal_compare(a.id, b.id); },
            [&](prefab_path item, const prefab_surface& row) { walk_surface(visit, item, row); });
        std::optional<patch_key_view> previous;
        std::optional<patch_key_view> duplicate;
        ordered(patches, prefab_path{}, "/patches", patch_order, [&](prefab_path item, const surface_patch& row) {
            const auto& current = row.data();
            if (!duplicate && previous == current.key)
                duplicate = current.key;
            previous = current.key;
            walk_patch(visit, item, current);
        });
        if (space)
            visit.ref(prefab_path{}, "/space", *space, true);
        if (duplicate)
            return duplicate_support_patch(*duplicate);
        return std::nullopt;
    });
}

std::optional<refusal> walk_ground_patch(const surface_patch& patch, ground_name_visitor visitor) noexcept {
    struct named_record {
        ground_name_visitor visitor;
        const topology_record* record;

        static std::optional<refusal> visit(void* context, const prefab_occurrence& name) noexcept {
            const auto& self = *static_cast<const named_record*>(context);
            return self.visitor.visit(self.visitor.context, self.record, name);
        }
    } names{visitor, nullptr};
    return walked([&]() -> std::optional<refusal> {
        const walk visit{{&names, named_record::visit}};
        auto own = patch.data();
        own.records = {};
        walk_patch(visit, prefab_path{}, own);
        for (const auto& record : patch.data().records) {
            names.record = &record;
            visit.record(prefab_path{}, record);
        }
        return std::nullopt;
    });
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
