#include "segment.hpp"
#include "map_ground.hpp"
#include "world_ground.hpp"

#include <algorithm>
#include <cmath>

namespace khaoz::worlddata::nav {
namespace {
constexpr double infinity = std::numeric_limits<double>::infinity();
}

template <class Ground>
endpoint_request<Ground>::endpoint_request(const Ground& ground, khaoz_nav_vector feet) noexcept
    : ground_(&ground), feet_(feet), footprint_(ground.columns(), {feet, feet}, ground.areas()) {}

template <class Ground> uint32_t endpoint_request<Ground>::step(uint32_t columns) noexcept {
    if (next_ == operation::endpoint_layer)
        return step_level();
    const auto taken = footprint_.step(columns);
    next_ =
        footprint_.next() == operation::done && footprint_.accepted() ? operation::endpoint_layer : footprint_.next();
    return taken;
}

template <class Ground> uint32_t endpoint_request<Ground>::step_level() noexcept {
    const auto [cell, resting] = ground_->on_level(feet_, level_);
    const auto levels = ground_->level_count(feet_);
    if (ground_->waits())
        return 0;
    const double distance = std::abs(static_cast<double>(feet_.y) - resting);
    if (distance < best_) {
        best_ = distance;
        candidate_ = cell;
    }
    if (++level_ >= levels) {
        if (best_ <= std::max(ground_->body().step, static_cast<double>(0.001F)) && ground_->accepted(candidate_))
            result_ = candidate_;
        next_ = operation::done;
    }
    return 1;
}

template <class Ground>
segment_request<Ground>::segment_request(const Ground& ground, khaoz_nav_segment segment, bool walk) noexcept
    : ground_(&ground), segment_(segment), walk_(walk), stage_(walk ? stage::from : stage::sweep),
      endpoint_(ground, segment.from), sweep_(ground.columns(), segment, ground.areas()) {}

template <class Ground> operation segment_request<Ground>::next() const noexcept {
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

template <class Ground> uint64_t segment_request<Ground>::advance(uint32_t quota) noexcept {
    const auto limit = quota == 0 ? std::numeric_limits<uint64_t>::max() : quota;
    uint64_t spent = 0;
    while (next() != operation::done && !ground_->waits()) {
        const auto weight = work_weight(next());
        const auto count = affordable(weight, limit, spent);
        if (count == 0)
            break;
        spent += static_cast<uint64_t>(step(count)) * weight;
    }
    return spent;
}

template <class Ground> uint32_t segment_request<Ground>::step(uint32_t columns) noexcept {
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

template <class Ground> uint32_t segment_request<Ground>::step_sweep(uint32_t columns) noexcept {
    const auto taken = sweep_.step(columns);
    if (sweep_.next() == operation::done)
        finish_sweep();
    return taken;
}

template <class Ground> uint32_t segment_request<Ground>::step_endpoint(uint32_t columns) noexcept {
    const auto taken = endpoint_.step(columns);
    if (endpoint_.next() != operation::done)
        return taken;
    const auto result = endpoint_.result();
    if (!result) {
        finish(false);
    } else if (stage_ == stage::from) {
        cell_ = *result;
        endpoint_ = endpoint_request<Ground>(*ground_, segment_.to);
        stage_ = stage::to;
    } else {
        to_ = *result;
        stage_ = stage::sweep;
    }
    return taken;
}

template <class Ground> void segment_request<Ground>::finish_sweep() noexcept {
    if (!walk_ || !sweep_.accepted() || cell_ == to_) {
        finish(sweep_.accepted());
        return;
    }
    stage_ = stage::crossing;
    apart_ = ground_->apart(cell_, to_);
    if (apart_)
        return;
    const auto [along_x, along_z, first] = ground_->axes(cell_);
    x_.start(cell_.x - first.x, to_.x - first.x, segment_.from.x, segment_.to.x, along_x);
    z_.start(cell_.z - first.z, to_.z - first.z, segment_.from.z, segment_.to.z, along_z);
}

template <class Ground> void segment_request<Ground>::step_crossing() noexcept {
    if (apart_) {
        finish(ground_->stair(cell_, to_));
        return;
    }
    const direction step{x_.next <= z_.next ? x_.direction : 0, z_.next <= x_.next ? z_.direction : 0};
    const auto next = step.x == 0 && step.z == 0 ? std::nullopt : ground_->walked(cell_, step);
    if (!next) {
        finish(false);
        return;
    }
    if (step.x != 0)
        x_.crossed(next->x, to_.x);
    if (step.z != 0)
        z_.crossed(next->z, to_.z);
    cell_ = *next;
    if (cell_.x == to_.x && cell_.z == to_.z)
        finish(cell_ == to_);
}

template <class Ground>
void segment_request<Ground>::axis::start(int cell, int target, float from, float to, grid_axis grid) noexcept {
    const double delta = static_cast<double>(to) - from;
    direction = delta > 0.0 ? 1 : delta < 0.0 ? -1 : 0;
    stride = direction == 0 ? infinity : grid.size / std::abs(delta);
    next = cell == target || direction == 0
               ? infinity
               : (grid.origin + (cell + (direction > 0 ? 1.0 : 0.0)) * grid.size - from) / delta;
}

template <class Ground> void segment_request<Ground>::axis::crossed(int cell, int target) noexcept {
    next = cell == target ? infinity : next + stride;
}

template <class Ground> void segment_request<Ground>::finish(bool accepted) noexcept {
    accepted_ = accepted;
    stage_ = stage::done;
}

template class endpoint_request<map_ground>;
template class endpoint_request<world_ground>;
template class segment_request<map_ground>;
template class segment_request<world_ground>;

} // namespace khaoz::worlddata::nav
