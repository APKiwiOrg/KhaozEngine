#pragma once

#include "ground_lattice.hpp"
#include "membership_coordinates.hpp"
#include "surface_pages.hpp"

#include <cstddef>
#include <cstdint>
#include <optional>
#include <span>

namespace khaoz::worlddata::map {

/// MapSurfaceRanges.Cells: every lattice cell that a world rectangle can touch, with one more on each side.
[[nodiscard]] exact_status window_cells(const membership_rect& world, const ground_frame& frame,
                                        surface_slot_rect& cells) noexcept;
[[nodiscard]] exact_status window_cells(const membership_rect& world, const ground_frame& frame, std::int64_t margin,
                                        surface_slot_rect& cells) noexcept;
[[nodiscard]] exact_status covering_cells(const membership_rect& world, const ground_frame& frame,
                                          surface_slot_rect& cells) noexcept;
/// MapSurfaceRanges.Slots: the slots that hold these cells.
[[nodiscard]] surface_slot_rect slots_of(surface_slot_rect cells) noexcept;
/// The one slot of a key as a rectangle.
[[nodiscard]] exact_status slot_range(patch_key_view key, surface_slot_rect& slots) noexcept;
/// MapSurfaceRanges.Rectangle: the lattice cells of a patch.
[[nodiscard]] exact_status patch_cells(const surface_patch_view& patch, surface_slot_rect& cells) noexcept;
/// MapSurfaceRanges.World: the ground under these lattice cells.
[[nodiscard]] exact_status world_of(surface_slot_rect cells, const ground_frame& frame,
                                    membership_rect& world) noexcept;

/// A rectangle of cells in a slot, by its first and its last cell.
struct cell_block {
    std::int32_t first;
    std::int32_t last;
};

/// MapSurfaceRanges.Blocks: visits rectangles of neighbouring cells that cover the given ones and nothing else.
template <typename Visit>
void each_block(patch_key_view lattice, std::span<const std::int32_t> cells, const Visit& visit) {
    // Within 2^31 cells nothing overflows. Beyond that a cell can overflow where the corners around it do not.
    constexpr std::int64_t near_slots = 16'777'216;
    const auto is_near = [](std::int64_t slot) { return slot > -near_slots && slot < near_slots; };
    const bool joins = is_near(lattice.slot_x) && is_near(lattice.slot_z);
    constexpr std::int32_t side = slot_cells_per_side;
    std::optional<cell_block> block;
    for (std::size_t at = 0; at < cells.size(); ++at) {
        cell_block row{cells[at], cells[at]};
        for (; joins && at + 1 < cells.size(); ++at) {
            const auto next = cells[at + 1];
            if (next != row.last + 1 || next / side != row.first / side)
                break;
            row.last = next;
        }
        if (joins && block && row.last == block->last + side && row.first % side == block->first % side) {
            block->last = row.last;
            continue;
        }
        if (block)
            visit(*block);
        block = row;
    }
    if (block)
        visit(*block);
}

} // namespace khaoz::worlddata::map
