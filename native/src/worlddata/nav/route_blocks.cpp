#include "path_world_store.hpp"
#include "search_question.hpp"

#include <algorithm>
#include <cmath>
#include <limits>
#include <unordered_set>

namespace khaoz::worlddata::nav {
namespace {

struct block_axis {
    double time, stride;
    int step;

    block_axis(double first, double last, int block_index) noexcept {
        const double delta = last - first;
        step = delta > 0 ? 1 : delta < 0 ? -1 : 0;
        stride = step == 0 ? std::numeric_limits<double>::infinity() : std::abs(1.0 / delta);
        time = step == 0 ? stride : (block_index + (step > 0 ? 1.0 : 0.0) - first) / delta;
    }
};

template <class Visit>
void crossed(const path_world& world, ground_point from, ground_point to, block_place begin, block_place end,
             Visit visit) {
    const auto frame = world.centers();
    const double size = static_cast<double>(frame.cell_size) * block_side;
    const auto axis = [size](float first, float last, float origin, int block_index) {
        return block_axis((static_cast<double>(first) - origin) / size, (static_cast<double>(last) - origin) / size,
                          block_index);
    };
    auto x = axis(from.x, to.x, frame.origin_x, begin.x);
    auto z = axis(from.z, to.z, frame.origin_z, begin.z);
    while (begin != end) {
        if (begin.z == end.z || (begin.x != end.x && x.time < z.time)) {
            begin.x += x.step;
            x.time += x.stride;
        } else if (begin.x == end.x || z.time < x.time) {
            begin.z += z.step;
            z.time += z.stride;
        } else {
            visit({begin.x + x.step, begin.z});
            visit({begin.x, begin.z + z.step});
            begin.x += x.step;
            begin.z += z.step;
            x.time += x.stride;
            z.time += z.stride;
        }
        visit(begin);
    }
}

} // namespace

std::shared_ptr<world_hold> path_world_store::keep_route(const world_hold& searched, khaoz_nav_vector start,
                                                         std::span<const raw_waypoint> route) const {
    if (route.empty() || searched.stream_.get() != this || !searched.list_)
        return {};
    const auto& world = *searched.list_;
    const auto start_cell = world.column_of(start.x, start.z);
    if (!start_cell)
        return {};
    auto held = std::make_shared<world_hold>();
    held->kind_ = hold_kind::route;
    held->stream_ = shared_from_this();
    std::unordered_set<const block*> seen;
    const auto visit = [&](block_place place) {
        if (const auto* found = world.find(place); found && seen.insert(found->facts.get()).second)
            held->blocks_.push_back(found->facts);
    };
    auto from = block_of(start_cell->x, start_cell->z);
    auto feet = ground_point{start.x, start.z};
    visit(from);
    for (const auto& waypoint : route) {
        const auto to = block_of(waypoint.cell.x, waypoint.cell.z);
        const auto target = ground_point{waypoint.x, waypoint.z};
        if (waypoint.incoming == incoming_edge::walk || waypoint.incoming == incoming_edge::stair)
            crossed(world, feet, target, from, to, visit);
        else
            visit(to);
        from = to;
        feet = target;
    }
    const std::scoped_lock server(budget_->mutex_);
    budget_->record(held);
    return held;
}

} // namespace khaoz::worlddata::nav
