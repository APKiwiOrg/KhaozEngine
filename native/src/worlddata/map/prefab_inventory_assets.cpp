#include "prefab_inventory_assets.hpp"

#include "map_write.hpp"
#include "support_payload.hpp"

#include <algorithm>
#include <iterator>

namespace khaoz::worlddata::map::inventory {
namespace {

payload_source source_of(const verified_asset_resource& resource) noexcept {
    const auto bytes = resource.bytes();
    // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast): Char views can alias byte storage.
    const std::string_view text(reinterpret_cast<const char*>(bytes.data()), bytes.size());
    return {text, resource.declaration().reference.id};
}

refusal missing(std::string_view id, asset_resource_kind kind) {
    return refusal(refusal_reason::asset_payload_not_captured)
        .resource_id(id)
        .expected_resource_kind(static_cast<std::uint8_t>(kind));
}

refusal opaque(std::string_view id, leaf_kind kind) {
    const auto support = kind == leaf_kind::support;
    return refusal(refusal_reason::asset_typed_payload_opaque)
        .resource_id(id)
        .expected_schema(support ? support_schema : light_schema)
        .subject_kind(support ? "support" : "light");
}

template <typename Payload> const auto& opened(const payload_result<Payload>& result) {
    if (const auto* error = std::get_if<refusal>(&result))
        reject(*error);
    return *std::get<std::unique_ptr<const payload_file<Payload>>>(result);
}

void charge_support(counter& count, const support_payload& value) {
    count.add(count.work.children, length(value.surfaces));
    count.add(count.work.reference_edges, length(value.references));
    for (const auto& surface : value.surfaces)
        count.add(count.work.reference_edges,
                  (surface.indoor_span ? 2 : 0) + surface.paint_target_surface_id.has_value());
    const auto order = stable_row_order(
        std::span(value.patches), [](const auto& a, const auto& b) { return key_compare(a.data().key, b.data().key); });
    for (const auto* patch : order) {
        const auto records = length(patch->data().records);
        count.add(count.work.children, records);
        count.product(count.work.reference_edges, records);
        count.patch(*patch, false);
    }
    count.check();
}

} // namespace

void suppressions::add(const attachment_edge& edge) {
    if (edge.kind == "Support")
        rows_[edge.placement].emplace(leaf_kind::support, edge.resource_id);
    if (edge.kind == "Light")
        rows_[edge.placement].emplace(leaf_kind::light, edge.resource_id);
}

const attachment_edges* suppressions::find(std::string_view placement) const noexcept {
    const auto found = rows_.find(placement);
    return found == rows_.end() ? nullptr : &found->second;
}

inventoried_prefab* inventory_assets::retained(const prefab_instance& instance) {
    if (instance.unpacked)
        return nullptr;
    const auto* resource = graph_.find_resource(instance.resource_id);
    const bool prefab = resource != nullptr && resource->declaration().kind == asset_resource_kind::prefab;
    if (instance.removed && (!prefab || resource->declaration().reference.sha256 != instance.resource_sha256))
        return nullptr;
    if (!prefab)
        reject(missing(instance.resource_id, asset_resource_kind::prefab));
    auto [entry, inserted] = prefabs_.try_emplace(instance.resource_id);
    if (inserted) {
        auto result = read_prefab_asset(source_of(*resource));
        if (const auto* error = std::get_if<refusal>(&result))
            reject(*error);
        entry->second.file = std::get<std::unique_ptr<const payload_file<prefab_asset>>>(std::move(result));
        for (const auto& row : entry->second.file->data().materialized_attachments)
            entry->second.suppressed.add({row.placement.id, row.kind, row.resource_id});
    }
    return &entry->second;
}

void inventory_assets::support(std::string_view id, bool allow_opaque) {
    if (opaque_supports_.contains(id)) {
        if (!allow_opaque)
            reject(opaque(id, leaf_kind::support));
        return;
    }
    const auto* resource = graph_.find_resource(id);
    if (resource == nullptr) {
        if (allow_opaque)
            return;
        reject(missing(id, asset_resource_kind::surface));
    }
    auto& measured = supports_[id];
    count_.cached(measured, [&] {
        const auto result = read_support_payload(source_of(*resource), payload_claim::detect);
        if (std::holds_alternative<opaque_payload>(result)) {
            if (!allow_opaque)
                reject(opaque(id, leaf_kind::support));
            opaque_supports_.insert(id);
            return;
        }
        charge_support(count_, opened(result).data());
    });
}

void inventory_assets::light(std::string_view id, bool allow_opaque) {
    const auto* resource = graph_.find_resource(id);
    if (allow_opaque && (resource == nullptr || opaque_lights_.contains(id)))
        return;
    // In the strict path these increments precede the light borrow.
    if (allow_opaque && resource != nullptr && !lights_.contains(id) &&
        !carries_typed_payload(source_of(*resource).bytes)) {
        opaque_lights_.insert(id);
        return;
    }
    count_.add(count_.work.children, 1);
    count_.add(count_.work.geometry_elements, 1);
    auto [entry, inserted] = lights_.try_emplace(id, false);
    if (inserted) {
        if (resource == nullptr)
            reject(missing(id, asset_resource_kind::light));
        const auto result = read_light_payload(source_of(*resource), payload_claim::detect);
        if (std::holds_alternative<opaque_payload>(result))
            reject(opaque(id, leaf_kind::light));
        entry->second = opened(result).data().owner.has_value();
    }
    count_.add(count_.work.reference_edges, entry->second);
    count_.check();
}

void inventory_assets::range(const asset_descriptor& leaf, leaf_inventory& indexes, interval bounds,
                             std::span<const std::size_t> omitted, bool allow_opaque) {
    const auto [begin, end] = bounds;
    const auto visit = [&] {
        constexpr std::size_t direct_size = 8;
        if (end - begin <= direct_size) {
            auto skip = omitted.begin();
            for (auto i = begin; i < end; ++i) {
                if (skip != omitted.end() && *skip == i)
                    ++skip;
                else if (i < leaf.support_resource_ids.size())
                    support(leaf.support_resource_ids[i], allow_opaque);
                else
                    light(leaf.light_resource_ids[i - leaf.support_resource_ids.size()], allow_opaque);
            }
            return;
        }
        const auto middle = begin + (end - begin) / 2;
        const auto split = static_cast<std::size_t>(std::ranges::lower_bound(omitted, middle) - omitted.begin());
        range(leaf, indexes, {begin, middle}, omitted.first(split), allow_opaque);
        range(leaf, indexes, {middle, end}, omitted.subspan(split), allow_opaque);
    };
    // A fitted total covers all earlier checkpoints because each counter only increases.
    if (omitted.empty())
        count_.cached(indexes.totals[allow_opaque][bounds], visit);
    else
        visit();
}

void inventory_assets::placement(const prefab_inventory_placement& row, const suppressions& excluded,
                                 bool allow_opaque) {
    const auto* leaf = graph_.find_asset(row.asset_id);
    if (leaf == nullptr)
        reject(refusal(refusal_reason::reference_missing).asset_id(row.asset_id).subject_kind("asset"));
    const auto support_count = leaf->support_resource_ids.size();
    const auto light_count = leaf->light_resource_ids.size();
    count_.add(count_.work.reference_edges, 1 + length(leaf->material_resource_ids) + length(leaf->lod_resource_ids) +
                                                length(leaf->support_resource_ids) + length(leaf->light_resource_ids) +
                                                leaf->collision_resource_id.has_value() +
                                                leaf->selection_resource_id.has_value() + row.support_binding);
    count_.check();
    if (support_count + light_count == 0)
        return;
    auto& indexes = leaves_[leaf];
    range(*leaf, indexes, {0, support_count + light_count}, indexes.excluded(*leaf, excluded.find(row.id)),
          allow_opaque);
}

std::span<const std::size_t> inventory_assets::leaf_inventory::excluded(const asset_descriptor& leaf,
                                                                        const attachment_edges* rows) {
    if (rows == nullptr)
        return {};
    auto [entry, inserted] = omissions.try_emplace(rows);
    auto& omitted = entry->second;
    if (!inserted)
        return omitted;
    const auto support_count = leaf.support_resource_ids.size();
    const auto light_count = leaf.light_resource_ids.size();
    if (rows->size() >= support_count + light_count) {
        for (std::size_t i = 0; i < support_count; ++i)
            if (rows->contains({leaf_kind::support, leaf.support_resource_ids[i]}))
                omitted.push_back(i);
        for (std::size_t i = 0; i < light_count; ++i)
            if (rows->contains({leaf_kind::light, leaf.light_resource_ids[i]}))
                omitted.push_back(support_count + i);
        return omitted;
    }
    if (ordinals.empty()) {
        for (std::size_t i = 0; i < support_count; ++i)
            ordinals.emplace(attachment_key{leaf_kind::support, leaf.support_resource_ids[i]}, i);
        for (std::size_t i = 0; i < light_count; ++i)
            ordinals.emplace(attachment_key{leaf_kind::light, leaf.light_resource_ids[i]}, support_count + i);
    }
    for (const auto& key : *rows) {
        const auto [first, last] = ordinals.equal_range(key);
        for (auto edge = first; edge != last; ++edge)
            omitted.push_back(edge->second);
    }
    std::ranges::sort(omitted);
    return omitted;
}

} // namespace khaoz::worlddata::map::inventory
