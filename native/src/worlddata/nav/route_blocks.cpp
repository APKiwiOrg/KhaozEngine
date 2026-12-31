#include "route_blocks.hpp"
#include "footprint_geometry.hpp"
#include "path_world_store.hpp"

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

/// Visits the blocks that a body of the world touches along a line.
template <class Visit> void for_touched(const path_world& world, uint32_t body, khaoz_nav_segment leg, Visit visit) {
    const double radius = world.identity().bodies[body].numbers.radius;
    const auto& extent = world.extent();
    const auto first = world.first_column();
    const auto size = world.size();
    const auto begin = block_of(first.x, first.z);
    const auto end = block_of(first.x + size.x - 1, first.z + size.z - 1);
    const double cell = extent.cell_size;
    const double stride = cell * block_side;
    const block_axis x{extent.min_x - first.x * cell, stride, begin.x, end.x};
    const block_axis z{extent.min_z - first.z * cell, stride, begin.z, end.z};
    if (leg.from.z > leg.to.z)
        std::swap(leg.from, leg.to);
    const auto first_z = z.index(leg.from.z - radius);
    const auto last_z = z.index(leg.to.z + radius);
    const auto first_x = x.index(std::min(leg.from.x, leg.to.x) - radius);
    const auto last_x = x.index(std::max(leg.from.x, leg.to.x) + radius);
    if (first_x == last_x && first_z == last_z) {
        visit({first_x, first_z});
        return;
    }

    const double dx = static_cast<double>(leg.to.x) - leg.from.x;
    const double dz = static_cast<double>(leg.to.z) - leg.from.z;
    for (int row = first_z; row <= last_z; ++row) {
        const double bottom = z.edge(row);
        const double enter = dz == 0.0 ? 0.0 : std::clamp((bottom - radius - leg.from.z) / dz, 0.0, 1.0);
        const double exit = dz == 0.0 ? 1.0 : std::clamp((bottom + stride + radius - leg.from.z) / dz, 0.0, 1.0);
        const auto [left, right] = std::minmax({enter * dx, exit * dx});
        const auto low_x = std::max(first_x, x.index(leg.from.x + left - radius));
        const auto high_x = std::min(last_x, x.index(leg.from.x + right + radius));
        for (int column = low_x; column <= high_x; ++column)
            if (touches(leg, {x.edge(column), bottom, stride}, radius))
                visit({column, row});
    }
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

} // namespace

std::optional<block_place> missing_under(const path_world& world, uint32_t body, khaoz_nav_segment line) noexcept {
    std::optional<block_place> missing;
    for_touched(world, body, line, [&](block_place place) {
        if (!missing && !world.find(place) && world.exists(place))
            missing = place;
    });
    return missing;
}

std::optional<block_place> missing_under(const path_world& world, uint32_t body, khaoz_nav_vector start,
                                         std::span<const raw_waypoint> route) noexcept {
    std::optional<block_place> missing;
    if (world.has_rim())
        for_legs(start, route, [&](khaoz_nav_segment leg) {
            if (!missing)
                missing = missing_under(world, body, leg);
        });
    return missing;
}

std::shared_ptr<world_hold> path_world_store::keep_route(const world_hold& searched, khaoz_nav_vector start,
                                                         std::span<const raw_waypoint> route) const {
    if (route.empty() || searched.stream_.get() != this || !searched.list_)
        return {};
    const auto& world = *searched.list_;
    if (!world.column_of(start.x, start.z) || missing_under(world, searched.body_, start, route))
        return {};
    auto held = std::make_shared<world_hold>();
    held->kind_ = hold_kind::route;
    held->body_ = searched.body_;
    held->stream_ = shared_from_this();
    std::unordered_set<const block*> seen;
    for_legs(start, route, [&](khaoz_nav_segment leg) {
        for_touched(world, searched.body_, leg, [&](block_place place) {
            if (const auto* found = world.find(place); found && seen.insert(found->facts.get()).second)
                held->blocks_.push_back(found->facts);
        });
    });
    const std::scoped_lock server(budget_->mutex_);
    budget_->record(held);
    return held;
}

} // namespace khaoz::worlddata::nav
