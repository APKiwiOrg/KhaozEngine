#include "surface_ranges.hpp"

#include <algorithm>
#include <limits>

namespace khaoz::worlddata::map {
namespace {

constexpr auto lowest = std::numeric_limits<std::int64_t>::min();
constexpr auto highest = std::numeric_limits<std::int64_t>::max();

bool increment(std::int64_t& value) noexcept {
    if (value == highest)
        return false;
    ++value;
    return true;
}

// Each edge is divided on its own, in C#'s order, and moved one cell outwards.
exact_status outward(exact_value edge, exact_value unit, bool upper, std::int64_t& cell) noexcept {
    exact_value place;
    if (const auto status = edge.divide_by(unit, place); status != exact_status::ok)
        return status;
    cell = upper ? place.ceiling() : place.floor();
    if (cell == (upper ? highest : lowest))
        return exact_status::overflow;
    cell += upper ? 1 : -1;
    return exact_status::ok;
}

} // namespace

exact_status window_cells(const membership_rect& world, const ground_frame& frame, surface_slot_rect& cells) noexcept {
    exact_value unit;
    const auto size = frame.lattice.cell_unit_metres;
    if (const auto status = exact_value::make(size.numerator, size.denominator, unit); status != exact_status::ok)
        return status;
    auto low = world.minimum.z;
    auto high = world.maximum.z;
    if (frame.lattice.rows == row_direction::negative_z) {
        if (const auto status = world.maximum.z.negate(low); status != exact_status::ok)
            return status;
        if (const auto status = world.minimum.z.negate(high); status != exact_status::ok)
            return status;
    }
    auto status = outward(world.minimum.x, unit, false, cells.min_x);
    if (status == exact_status::ok)
        status = outward(low, unit, false, cells.min_z);
    if (status == exact_status::ok)
        status = outward(world.maximum.x, unit, true, cells.max_x);
    if (status == exact_status::ok)
        status = outward(high, unit, true, cells.max_z);
    return status;
}

surface_slot_rect slots_of(surface_slot_rect cells) noexcept {
    return {floor_slot(cells.min_x), floor_slot(cells.min_z), floor_slot(cells.max_x - 1) + 1,
            floor_slot(cells.max_z - 1) + 1};
}

exact_status slot_range(patch_key_view key, surface_slot_rect& slots) noexcept {
    slots = {key.slot_x, key.slot_z, key.slot_x, key.slot_z};
    return increment(slots.max_x) && increment(slots.max_z) ? exact_status::ok : exact_status::overflow;
}

exact_status patch_cells(const surface_patch_view& patch, surface_slot_rect& cells) noexcept {
    constexpr auto farthest = highest / slot_cells_per_side;
    const auto& [surface, slot_x, slot_z] = patch.key;
    if (slot_x < -farthest || slot_x >= farthest || slot_z < -farthest || slot_z >= farthest)
        return exact_status::overflow;
    const auto x = slot_x * slot_cells_per_side + patch.rectangle.min_x;
    const auto z = slot_z * slot_cells_per_side + patch.rectangle.min_z;
    cells = {x, z, x + patch.rectangle.width, z + patch.rectangle.depth};
    return exact_status::ok;
}

exact_status world_of(surface_slot_rect cells, const ground_frame& frame, membership_rect& world) noexcept {
    exact_xz first;
    exact_xz second;
    if (const auto status = frame_world(frame, {cells.min_x, cells.min_z, 1}, first); status != exact_status::ok)
        return status;
    if (const auto status = frame_world(frame, {cells.max_x, cells.max_z, 1}, second); status != exact_status::ok)
        return status;
    world = {{first.x, std::min(first.z, second.z)}, {second.x, std::max(first.z, second.z)}};
    return exact_status::ok;
}

} // namespace khaoz::worlddata::map
