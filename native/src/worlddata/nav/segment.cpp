#include "segment.hpp"

#include <algorithm>
#include <cmath>

namespace khaoz::worlddata::nav {
namespace {

constexpr double infinity = std::numeric_limits<double>::infinity();

bool can_walk(const map& owner, node from, node to) noexcept {
    const auto source = owner.cell(from);
    if (!source.accepted || !owner.cell(to).accepted)
        return false;
    if (from.layer == to.layer) {
        for (std::size_t i = 0; i < directions.size(); ++i)
            if ((source.exits & (1u << i)) && to.x - from.x == directions[i].x && to.z - from.z == directions[i].z)
                return true;
    }
    return std::ranges::any_of(owner.links(from), [&](const auto& link) {
        return link.kind == KHAOZ_NAV_LINK_STAIR && to == node{link.to_layer, link.to_x, link.to_z};
    });
}

} // namespace

endpoint_request::endpoint_request(const view& view, khaoz_nav_vector feet) noexcept
    : map_(view.owner.get()), feet_(feet), footprint_(*map_, {feet, feet}, view.areas) {}

uint32_t endpoint_request::step(uint32_t columns) noexcept {
    if (next_ != operation::endpoint_layer) {
        const auto taken = footprint_.step(columns);
        next_ = footprint_.next() == operation::done && footprint_.accepted() ? operation::endpoint_layer
                                                                              : footprint_.next();
        return taken;
    }
    const auto& grid = map_->layers[static_cast<std::size_t>(layer_)];
    if (const auto position = grid.cell_of(feet_.x, feet_.z)) {
        const double resting = grid.cell(position->x, position->z).resting;
        const double distance = std::abs(static_cast<double>(feet_.y) - resting);
        if (distance < best_) {
            best_ = distance;
            candidate_ = {layer_, position->x, position->z};
        }
    }
    ++layer_;
    if (static_cast<std::size_t>(layer_) == map_->layers.size()) {
        if (best_ <= std::max(map_->body.step, static_cast<double>(0.001F)) && map_->cell(candidate_).accepted)
            result_ = candidate_;
        next_ = operation::done;
    }
    return 1;
}

segment_request::segment_request(const view& view, khaoz_nav_segment segment, bool walk) noexcept
    : view_(&view), segment_(segment), walk_(walk), stage_(walk ? stage::from : stage::sweep),
      endpoint_(view, segment.from), sweep_(*view.owner, segment, view.areas) {}

operation segment_request::next() const noexcept {
    switch (stage_) {
    case stage::from:
    case stage::to:
        return endpoint_.next();
    case stage::sweep:
        return sweep_.next();
    case stage::crossing:
        return operation::cell_crossing;
    case stage::done:
        return operation::done;
    }
    return operation::done;
}

uint64_t segment_request::advance(uint32_t quota) noexcept {
    const auto limit = quota == 0 ? std::numeric_limits<uint64_t>::max() : quota;
    uint64_t spent = 0;
    while (next() != operation::done) {
        const auto weight = work_weight(next());
        const auto count = affordable(weight, limit, spent);
        if (count == 0)
            break;
        spent += static_cast<uint64_t>(step(count)) * weight;
    }
    return spent;
}

uint32_t segment_request::step(uint32_t columns) noexcept {
    switch (stage_) {
    case stage::from:
    case stage::to:
        return step_endpoint(columns);
    case stage::sweep:
        return step_sweep(columns);
    case stage::crossing:
        step_crossing();
        break;
    case stage::done:
        break;
    }
    return 1;
}

uint32_t segment_request::step_sweep(uint32_t columns) noexcept {
    const auto taken = sweep_.step(columns);
    if (sweep_.next() == operation::done)
        finish_sweep();
    return taken;
}

uint32_t segment_request::step_endpoint(uint32_t columns) noexcept {
    const auto taken = endpoint_.step(columns);
    if (endpoint_.next() != operation::done)
        return taken;
    const auto result = endpoint_.result();
    if (!result) {
        finish(false);
    } else if (stage_ == stage::from) {
        from_ = *result;
        endpoint_ = endpoint_request(*view_, segment_.to);
        stage_ = stage::to;
    } else {
        to_ = *result;
        stage_ = stage::sweep;
    }
    return taken;
}

void segment_request::finish_sweep() noexcept {
    if (!walk_ || !sweep_.accepted() || from_ == to_) {
        finish(sweep_.accepted());
        return;
    }
    stage_ = stage::crossing;
    if (from_.layer != to_.layer)
        return;
    const auto& grid = view_->owner->layers[static_cast<std::size_t>(from_.layer)].grid;
    cell_ = {from_.x, from_.z};
    x_.start(cell_.x, to_.x, segment_.from.x, segment_.to.x, {grid.origin_x, grid.cell_size});
    z_.start(cell_.z, to_.z, segment_.from.z, segment_.to.z, {grid.origin_z, grid.cell_size});
}

void segment_request::step_crossing() noexcept {
    if (from_.layer != to_.layer) {
        finish(can_walk(*view_->owner, from_, to_));
        return;
    }
    const int nx = cell_.x + (x_.next <= z_.next ? x_.direction : 0);
    const int nz = cell_.z + (z_.next <= x_.next ? z_.direction : 0);
    if ((nx == cell_.x && nz == cell_.z) ||
        !can_walk(*view_->owner, {from_.layer, cell_.x, cell_.z}, {from_.layer, nx, nz})) {
        finish(false);
        return;
    }
    if (nx != cell_.x)
        x_.crossed(nx, to_.x);
    if (nz != cell_.z)
        z_.crossed(nz, to_.z);
    cell_ = {nx, nz};
    if (nx == to_.x && nz == to_.z)
        finish(true);
}

void segment_request::axis::start(int cell, int target, float from, float to, grid_axis grid) noexcept {
    const double delta = static_cast<double>(to) - from;
    direction = delta > 0.0 ? 1 : delta < 0.0 ? -1 : 0;
    stride = direction == 0 ? infinity : grid.size / std::abs(delta);
    next = cell == target || direction == 0
               ? infinity
               : (grid.origin + (cell + (direction > 0 ? 1.0 : 0.0)) * grid.size - from) / delta;
}

void segment_request::axis::crossed(int cell, int target) noexcept { next = cell == target ? infinity : next + stride; }

void segment_request::finish(bool accepted) noexcept {
    accepted_ = accepted;
    stage_ = stage::done;
}

} // namespace khaoz::worlddata::nav
