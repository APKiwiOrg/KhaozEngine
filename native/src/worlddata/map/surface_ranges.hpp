#pragma once

#include "ground_lattice.hpp"
#include "membership_coordinates.hpp"
#include "surface_pages.hpp"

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

} // namespace khaoz::worlddata::map
