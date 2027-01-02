#pragma once

#include "native_bound_slots.hpp"
#include "posed_surface.hpp"
#include "surface_page_lookup.hpp"

#include <array>
#include <cstdint>
#include <span>

namespace khaoz::worlddata::map {

/// The smallest rectangle of the world around these cells of a slot, of which there is at least one.
[[nodiscard]] membership_rect effective_cells_extent(const fp::FpScope& scope, const ground_frame& frame,
                                                     const resource_pose* pose, patch_key_view lattice,
                                                     std::span<const std::int32_t> cells);
/// The cells at the corners of the smallest box around these cells. A corner of the slot itself can lie where no exact
/// value does.
[[nodiscard]] std::array<std::int32_t, 4> corner_cells(std::span<const std::int32_t> cells) noexcept;
/// The slots of a surface that a window asks for under a rectangle of the world.
[[nodiscard]] surface_slot_rect effective_slots_around(const fp::FpScope& scope, const effective_surface& surface,
                                                       const membership_rect& rectangle);

/// One window collects its bounds more than once, and its checks count on.
[[nodiscard]] std::vector<patch_key_view> collect_effective_bound_slots(const space_scope& scope,
                                                                        const acquisition_facts& facts,
                                                                        const acquisition_keys& reserved,
                                                                        const bound_surface_lookup& surface,
                                                                        surface_page_budget& checks);

} // namespace khaoz::worlddata::map
