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

/// The rest at a point near a stand, which lies in the column of the point or in one beside it. Nothing when no step
/// or stair joins the two, and when the ground then waits for a block.
///
/// Between the centres the height is bilinear in each quarter of a cell. On the border of two cells that a step or a
/// stair joins, both have the middle of their heights, and on a corner all cells that are joined around it have their
/// mean. So the height is the same from both sides of each border that a body can cross, and a cell that is not joined
/// has no part in it.
[[nodiscard]] std::optional<rest> rest_near(const world_ground& ground, node stand, ground_point point) noexcept;

/// The rest at a point on the level whose stand is nearest to the height of the point.
[[nodiscard]] std::optional<rest> rest_at(const world_ground& ground, khaoz_nav_vector point) noexcept;

} // namespace khaoz::worlddata::nav
