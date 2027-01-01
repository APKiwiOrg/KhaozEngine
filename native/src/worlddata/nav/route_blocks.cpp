#include "route_blocks.hpp"
#include "footprint_geometry.hpp"
#include "path_world_store.hpp"
#include "way_back.hpp"

#include <algorithm>
#include <cmath>
#include <unordered_set>
#include <utility>

namespace khaoz::worlddata::nav {
namespace {

struct block_axis {
    double origin, size;
    int first, last;

    [[nodiscard]] int index(double coordinate) const noexcept {
        return static_cast<int>(std::clamp(std::floor((coordinate - origin) / size), static_cast<double>(first),
                                           static_cast<double>(last)));
    }

    [[nodiscard]] double edge(int block_index) const noexcept { return origin + block_index * size; }
};

struct block_axes {
    block_axis x, z;
};

block_axes axes_of(const path_world& world) noexcept {
    const auto& extent = world.extent();
    const auto first = world.first_column();
    const auto size = world.size();
    const auto begin = block_of(first.x, first.z);
    const auto end = block_of(first.x + size.x - 1, first.z + size.z - 1);
    const double cell = extent.cell_size;
    const double stride = cell * block_side;
    return {{extent.min_x - first.x * cell, stride, begin.x, end.x},
            {extent.min_z - first.z * cell, stride, begin.z, end.z}};
}

/// How much larger a block counts, on each side.
double beyond_edge(const path_world& world, route_reach reach) noexcept {
    if (reach == route_reach::footprint)
        return 0.0;
    const auto& extent = world.extent();
    const float farthest =
        std::max({std::abs(extent.min_x), std::abs(extent.min_z), std::abs(extent.max_x), std::abs(extent.max_z)});
    // The centre of a column and the feet are rounded to a float.
    return extent.cell_size * 0.5 + farthest * 0x1p-22;
}

/// Visits the blocks within the reach of a body of the world along a line.
template <class Visit>
void for_touched(const path_world& world, uint32_t body, khaoz_nav_segment leg, route_reach reach, Visit visit) {
    const double beyond = beyond_edge(world, reach);
    const double radius = world.identity().bodies[body].numbers.radius;
    const auto [x, z] = axes_of(world);
    const double stride = x.size;
    if (leg.from.z > leg.to.z)
        std::swap(leg.from, leg.to);
    const double around = radius + beyond;
    const auto first_z = z.index(leg.from.z - around);
    const auto last_z = z.index(leg.to.z + around);
    const auto first_x = x.index(std::min(leg.from.x, leg.to.x) - around);
    const auto last_x = x.index(std::max(leg.from.x, leg.to.x) + around);
    if (first_x == last_x && first_z == last_z) {
        visit({first_x, first_z});
        return;
    }

    const double dx = static_cast<double>(leg.to.x) - leg.from.x;
    const double dz = static_cast<double>(leg.to.z) - leg.from.z;
    for (int row = first_z; row <= last_z; ++row) {
        const double bottom = z.edge(row);
        const double enter = dz == 0.0 ? 0.0 : std::clamp((bottom - around - leg.from.z) / dz, 0.0, 1.0);
        const double exit = dz == 0.0 ? 1.0 : std::clamp((bottom + stride + around - leg.from.z) / dz, 0.0, 1.0);
        const auto [left, right] = std::minmax({enter * dx, exit * dx});
        const auto low_x = std::max(first_x, x.index(leg.from.x + left - around));
        const auto high_x = std::min(last_x, x.index(leg.from.x + right + around));
        for (int column = low_x; column <= high_x; ++column)
            if (touches(leg, {x.edge(column) - beyond, bottom - beyond, stride + 2.0 * beyond}, radius))
                visit({column, row});
    }
}

/// Visits the blocks that decide where a body near an edge goes back to. Around each place of the way it looks for
/// walks on the same slope, from up to a radius and a column and a half away to the next column.
template <class Visit> void for_reached(const path_world& world, uint32_t body, khaoz_nav_vector start, Visit visit) {
    const double radius = world.identity().bodies[body].numbers.radius;
    const double cell = world.extent().cell_size;
    const double around = way_back_reach(radius, cell) + radius + 2.5 * cell;
    const auto [x, z] = axes_of(world);
    for (int row = z.index(start.z - around); row <= z.index(start.z + around); ++row)
        for (int column = x.index(start.x - around); column <= x.index(start.x + around); ++column)
            visit(block_place{column, row});
}

/// Visits where a body touches the ground on a route, first at rest and then leg by leg.
template <class Visit> void for_legs(khaoz_nav_vector start, std::span<const raw_waypoint> route, Visit visit) {
    auto feet = start;
    visit(khaoz_nav_segment{feet, feet});
    for (const auto& waypoint : route) {
        const khaoz_nav_vector target{waypoint.x, 0.0F, waypoint.z};
        visit(on_ground_along({feet, target}, waypoint.incoming));
        feet = target;
    }
}

std::optional<block_place> missing_within(const path_world& world, uint32_t body, khaoz_nav_segment line,
                                          route_reach reach) noexcept {
    std::optional<block_place> missing;
    for_touched(world, body, line, reach, [&](block_place place) {
        if (!missing && !world.find(place) && world.exists(place))
            missing = place;
    });
    return missing;
}

} // namespace

std::optional<block_place> missing_under(const path_world& world, uint32_t body, khaoz_nav_segment line) noexcept {
    return missing_within(world, body, line, route_reach::footprint);
}

std::optional<block_place> missing_under(const path_world& world, uint32_t body, khaoz_nav_vector start,
                                         std::span<const raw_waypoint> route, route_reach reach) noexcept {
    std::optional<block_place> missing;
    if (world.has_rim())
        for_legs(start, route, [&](khaoz_nav_segment leg) {
            if (!missing)
                missing = missing_within(world, body, leg, reach);
        });
    return missing;
}

std::optional<block_place> missing_around(const path_world& world, uint32_t body, khaoz_nav_vector start) noexcept {
    std::optional<block_place> missing;
    if (world.has_rim())
        for_reached(world, body, start, [&](block_place place) {
            if (!missing && !world.find(place) && world.exists(place))
                missing = place;
        });
    return missing;
}

std::shared_ptr<world_hold> path_world_store::keep_route(const world_hold& searched, khaoz_nav_vector start,
                                                         std::span<const raw_waypoint> route, bool goes_back) const {
    if (route.empty() || searched.stream_.get() != this || !searched.list_)
        return {};
    const auto& world = *searched.list_;
    if (!world.column_of(start.x, start.z) ||
        missing_under(world, searched.body_, start, route, route_reach::footprint))
        return {};
    auto held = std::make_shared<world_hold>();
    held->kind_ = hold_kind::route;
    held->body_ = searched.body_;
    held->stream_ = shared_from_this();
    std::unordered_set<const block*> seen;
    const auto keep = [&](block_place place) {
        if (const auto* found = world.find(place); found && seen.insert(found->facts.get()).second)
            held->blocks_.push_back(found->facts);
    };
    for_legs(start, route,
             [&](khaoz_nav_segment leg) { for_touched(world, searched.body_, leg, route_reach::rests, keep); });
    if (goes_back)
        for_reached(world, searched.body_, start, keep);
    const std::scoped_lock server(budget_->mutex_);
    budget_->record(held);
    return held;
}

} // namespace khaoz::worlddata::nav
