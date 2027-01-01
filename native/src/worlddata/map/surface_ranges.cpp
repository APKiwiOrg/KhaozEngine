#include "surface_ranges.hpp"

#include "search_margin.hpp"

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

// Each edge is divided on its own, in C#'s order, and moved outwards.
exact_status outward(exact_value edge, exact_value unit, bool upper, std::int64_t margin, std::int64_t& cell) noexcept {
    exact_value place;
    if (const auto status = edge.divide_by(unit, place); status != exact_status::ok)
        return status;
    cell = upper ? place.ceiling() : place.floor();
    if (upper ? cell > highest - margin : cell < lowest + margin)
        return exact_status::overflow;
    cell += upper ? margin : -margin;
    return exact_status::ok;
}

exact_status cells_of(const membership_rect& world, const ground_frame& frame, std::int64_t margin,
                      surface_slot_rect& cells) noexcept {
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
    auto status = outward(world.minimum.x, unit, false, margin, cells.min_x);
    if (status == exact_status::ok)
        status = outward(low, unit, false, margin, cells.min_z);
    if (status == exact_status::ok)
        status = outward(world.maximum.x, unit, true, margin, cells.max_x);
    if (status == exact_status::ok)
        status = outward(high, unit, true, margin, cells.max_z);
    return status;
}

} // namespace

exact_status window_cells(const membership_rect& world, const ground_frame& frame, surface_slot_rect& cells) noexcept {
    return cells_of(world, frame, search_margin::added_cells, cells);
}

exact_status window_cells(const membership_rect& world, const ground_frame& frame, std::int64_t margin,
                          surface_slot_rect& cells) noexcept {
    return margin >= 0 ? cells_of(world, frame, margin, cells) : exact_status::overflow;
}

exact_status covering_cells(const membership_rect& world, const ground_frame& frame,
                            surface_slot_rect& cells) noexcept {
    return cells_of(world, frame, 0, cells);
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
    constexpr auto first_slot = lowest / slot_cells_per_side;
    constexpr auto last_slot = highest / slot_cells_per_side;
    const auto& [surface, slot_x, slot_z] = patch.key;
    if (slot_x < first_slot || slot_x > last_slot || slot_z < first_slot || slot_z > last_slot)
        return exact_status::overflow;
    const auto add = [](std::int64_t value, std::int32_t offset, std::int64_t& sum) {
        if (offset < 0 ? value < lowest - offset : value > highest - offset)
            return false;
        sum = value + offset;
        return true;
    };
    const auto& rectangle = patch.rectangle;
    if (!add(slot_x * slot_cells_per_side, rectangle.min_x, cells.min_x) ||
        !add(slot_z * slot_cells_per_side, rectangle.min_z, cells.min_z) ||
        !add(cells.min_x, rectangle.width, cells.max_x) || !add(cells.min_z, rectangle.depth, cells.max_z))
        return exact_status::overflow;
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
