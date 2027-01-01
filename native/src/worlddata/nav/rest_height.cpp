#include "rest_height.hpp"
#include "stand_joins.hpp"

#include <algorithm>
#include <cmath>

namespace khaoz::worlddata::nav {
namespace {

struct loaded_stands {
    const world_columns* columns;
    [[nodiscard]] const block_body* at(direction column) const noexcept { return columns->body_at(column.x, column.z); }
};

std::optional<node> stand_under(const stand_joins<const loaded_stands>& joins, node stand, direction column) noexcept {
    const direction step{column.x - stand.x, column.z - stand.z};
    if (step.x == 0 && step.z == 0)
        return stand;
    if (std::abs(step.x) > 1 || std::abs(step.z) > 1)
        return std::nullopt;
    return step.x == 0 || step.z == 0 ? joins.joined(stand, step) : joins.across(stand, step);
}

} // namespace

std::optional<rest> rest_near(const world_ground& ground, node stand, ground_point point) noexcept {
    const auto column = ground.world().column_of(point.x, point.z);
    if (!column || !ground.has(stand))
        return std::nullopt;
    const loaded_stands stands{&ground.columns()};
    const stand_joins joins(stands);
    const auto under = stand_under(joins, stand, *column);
    if (ground.waits() || !under)
        return std::nullopt;
    const auto centres = ground.world().centers();
    const auto centre = centres.at(column->x, column->z);
    const float height =
        joins.height_at(*under, {point.x, centre.x, centres.cell_size}, {point.z, centre.z, centres.cell_size});
    const float water = ground.water_height(*column);
    if (ground.waits())
        return std::nullopt;
    return rest{*under, height, water > height ? water - height : 0.0F};
}

std::optional<rest> rest_at(const world_ground& ground, khaoz_nav_vector point) noexcept {
    const auto column = ground.world().column_of(point.x, point.z);
    if (!column)
        return std::nullopt;
    return rest_near(ground, {ground.nearest_rank(point), column->x, column->z}, {point.x, point.z});
}

} // namespace khaoz::worlddata::nav
