#pragma once

#include "collision_bake.hpp"
#include "collision_map.hpp"

#include <cstdint>

namespace khaoz::worlddata::tiles {

/// Whether the plane counts agree, unless the rectangle is empty, and 32-bit counts can describe the result.
[[nodiscard]] bool can_rebake(const version& snapshot, const collision_map_view& prior, const tile_rect& dirty);

/// Bakes the grown rectangle on one plane of a copy of the map. Needs can_rebake. Empty when a read fails.
[[nodiscard]] collision_result rebake_collision(const fp::FpScope& scope, const version& snapshot,
                                                const collision_map_view& prior, tile_rect dirty, std::int32_t plane,
                                                product_outcome& outcome);

} // namespace khaoz::worlddata::tiles
