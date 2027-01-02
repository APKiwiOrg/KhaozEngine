#pragma once

#include "acquisition_facts.hpp"
#include "membership_coordinates.hpp"

#include <functional>
#include <set>
#include <string_view>

namespace khaoz::worlddata::map {

using bound_surface_lookup = std::function<const effective_surface&(std::string_view)>;

[[nodiscard]] std::optional<lattice_rect> near_footprint_cells(const ground_frame& frame, patch_key_view lattice,
                                                               const membership_rect& window) noexcept;
[[nodiscard]] bool footprint_range_contains(lattice_rect near, std::int32_t cell) noexcept;

/// What a window has asked the bounds of. All slots of it were read in its own round, so no later one asks again.
struct asked_bounds {
    std::set<const space_footprint*> footprints;
    std::set<std::string_view> floors;
};

/// Charge every fresh slot before returning any of the keys to the payload reader.
[[nodiscard]] std::vector<patch_key_view>
collect_native_bound_slots(const space_scope& scope, const acquisition_facts& facts, const acquisition_keys& reserved,
                           const bound_surface_lookup& surface, asked_bounds& asked);

} // namespace khaoz::worlddata::map
