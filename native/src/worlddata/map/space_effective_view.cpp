#include "space_effective_view.hpp"

#include "map_text.hpp"

#include <algorithm>
#include <array>
#include <numeric>
#include <utility>

namespace khaoz::worlddata::map {

std::string_view record_type_name(const record_payload& payload) noexcept {
    constexpr std::array names{"MapSurfaceSeam", "MapBoundaryChain",     "MapWallStrip",
                               "MapCavePortal",  "MapHorizontalOpening", "MapVerticalLink",
                               "MapSpaceDoc",    "MapPrismDomain",       "MapSpaceFootprint"};
    static_assert(names.size() == std::variant_size_v<record_payload>);
    return names[payload.index()];
}

const space_record_read* map_effective_view::record_witness(std::string_view id) const noexcept {
    if (witness_by_id.empty()) {
        const auto found = std::ranges::find(records, id, [](const auto& row) { return row.reference.id; });
        return found == records.end() ? nullptr : &*found;
    }
    const auto found =
        std::ranges::lower_bound(witness_by_id, id, {}, [&](auto index) { return records[index].reference.id; });
    return found == witness_by_id.end() || records[*found].reference.id != id ? nullptr : &records[*found];
}

std::vector<std::size_t> order_surfaces(const map_effective_view& view) {
    std::vector<std::size_t> order(view.surfaces.size());
    std::iota(order.begin(), order.end(), std::size_t{0});
    std::ranges::sort(order, {}, [&](std::size_t i) { return std::pair{view.surfaces[i].ground.id, i}; });
    return order;
}

const effective_surface* find_surface(std::span<const effective_surface> surfaces, std::span<const std::size_t> by_id,
                                      std::string_view id) noexcept {
    const auto found = std::ranges::lower_bound(by_id, id, {}, [&](auto index) { return surfaces[index].ground.id; });
    return found == by_id.end() || surfaces[*found].ground.id != id ? nullptr : &surfaces[*found];
}

const effective_surface* map_effective_view::surface(std::string_view id) const noexcept {
    if (!surfaces_by_id.empty())
        return find_surface(surfaces, surfaces_by_id, id);
    const auto found = std::ranges::find(surfaces, id, [](const auto& row) { return row.ground.id; });
    return found == surfaces.end() ? nullptr : &*found;
}

const space_patch_read* map_effective_view::read(patch_key_view key) const noexcept {
    const auto found = std::ranges::lower_bound(
        reads, key, [](patch_key_view a, patch_key_view b) { return key_compare(a, b) < 0; }, &space_patch_read::key);
    return found == reads.end() || found->key != key ? nullptr : &*found;
}

space_lookup_patch map_effective_view::patch(patch_key_view key) const noexcept {
    space_lookup_patch result;
    if (const auto* found = read(key))
        result = {found->status, found->payload};
    if (!has_effective_context || result.payload != nullptr)
        return result;
    const bool covered = result.status == surface_patch_status::unloaded &&
                         std::ranges::any_of(known_empty, [&](const space_empty_range& range) {
                             return range.surface_id == key.surface_id && range.slots.contains(key.slot_x, key.slot_z);
                         });
    if (covered || (lists_every_surface && surface(key.surface_id) != nullptr))
        result.status = surface_patch_status::known_empty;
    return result;
}

bool map_effective_view::has_no_patch_in_window(patch_key_view key, std::uint8_t role) const noexcept {
    return status == space_acquire_status::complete && !scope.min_y && !scope.max_y && !scope.space_ids &&
           std::ranges::find(scope.roles, static_cast<surface_role>(role)) != scope.roles.end() && read(key) == nullptr;
}

int compare_record_ref(record_ref a, record_ref b) noexcept {
    const auto anchors = key_compare(a.anchor, b.anchor);
    return anchors == 0 ? ordinal_compare(a.id, b.id) : anchors;
}

bool map_effective_view::holds(const space_patch_read& read, std::string_view record_id) const noexcept {
    return !read.aside ||
           std::ranges::binary_search(
               records, record_ref{record_id, read.key},
               [](record_ref a, record_ref b) { return compare_record_ref(a, b) < 0; }, &space_record_read::reference);
}

space_lookup_record map_effective_view::record(record_ref reference) const noexcept {
    if (record_index) {
        const auto found = std::ranges::lower_bound(
            *record_index, reference, [](record_ref a, record_ref b) { return compare_record_ref(a, b) < 0; },
            [](const space_indexed_record& row) { return record_ref{row.record->id, row.anchor}; });
        if (found != record_index->end() && found->anchor == reference.anchor && found->record->id == reference.id)
            return {surface_patch_status::present, found->record};
    }
    const auto* found = read(reference.anchor);
    if (found == nullptr)
        return {surface_patch_status::unloaded, nullptr};
    if (found->payload == nullptr)
        return {found->status == surface_patch_status::present ? surface_patch_status::missing : found->status,
                nullptr};
    if (record_index && !found->aside)
        return {surface_patch_status::missing, nullptr};
    const auto records_in_patch = found->payload->data().records;
    const auto record = std::ranges::find(records_in_patch, reference.id, &topology_record::id);
    if (record != records_in_patch.end())
        return holds(*found, reference.id) ? space_lookup_record{found->status, &*record}
                                           : space_lookup_record{surface_patch_status::unloaded, nullptr};
    return {surface_patch_status::missing, nullptr};
}

} // namespace khaoz::worlddata::map
