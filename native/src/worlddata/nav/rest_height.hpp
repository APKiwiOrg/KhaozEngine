#pragma once

#include "world_ground.hpp"

namespace khaoz::worlddata::nav {

/// How a body rests at a point, by the heights that are stored for the cell centres around it.
struct rest {
    node stand;
    float height;
    /// From the height up to the water in the column of the point, or zero.
    float water_depth;
};

/// The rest at a point beside a stand. Nothing when no step or stair joins the two, or when a block is missing.
[[nodiscard]] std::optional<rest> rest_near(const world_ground& ground, node stand, ground_point point) noexcept;

/// The rest at a point on the level whose stand is nearest to the height of the point.
[[nodiscard]] std::optional<rest> rest_at(const world_ground& ground, khaoz_nav_vector point) noexcept;

} // namespace khaoz::worlddata::nav
