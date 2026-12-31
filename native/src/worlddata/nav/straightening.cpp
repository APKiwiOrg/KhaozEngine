#include "straightening.hpp"
#include "map_ground.hpp"
#include "world_ground.hpp"

#include <cmath>

namespace khaoz::worlddata::nav {
namespace {

// Just under half a cell keeps a side line off the cell boundary, so an axis-aligned segment judges both sides alike
// while an oblique one still enters both neighbour rows where the body can.
constexpr float side_offset_cells = 0.499F;

khaoz_nav_vector offset(khaoz_nav_vector feet, double x, double z) noexcept {
    return {static_cast<float>(feet.x + x), feet.y, static_cast<float>(feet.z + z)};
}

} // namespace

template <class Ground>
void straightening<Ground>::begin(const Ground& ground, khaoz_nav_vector start, std::span<const raw_waypoint> raw) {
    ground_ = &ground;
    raw_ = raw;
    kept_.clear();
    out_.clear();
    guard_.reset();
    straightened_ = false;
    next_ = straighten_operation::done;
    if (raw.size() < 2)
        return;
    validation_ = 0;
    next_anchor_ = 0;
    anchor_feet_ = start;
    anchor_known_ = true;
    next_ = straighten_operation::validate_feet;
}

template <class Ground> void straightening<Ground>::release() noexcept {
    guard_.reset();
    ground_ = nullptr;
}

template <class Ground> std::size_t straightening<Ground>::storage_bytes() const noexcept {
    return (kept_.capacity() + out_.capacity()) * sizeof(raw_waypoint);
}

template <class Ground> uint32_t straightening<Ground>::step(uint32_t columns) {
    switch (next_) {
    case straighten_operation::validate_feet:
        if (!feet_of(raw_[validation_]))
            next_ = straighten_operation::done;
        else if (++validation_ == raw_.size())
            start_anchor();
        break;
    case straighten_operation::candidate:
        test_candidate();
        break;
    case straighten_operation::segment:
        return test_segment(columns);
    case straighten_operation::side_offsets:
        start_sides();
        break;
    case straighten_operation::keep_anchor:
        keep_anchor();
        break;
    case straighten_operation::allocate:
        out_.resize(kept_.size());
        copied_ = 0;
        next_ = straighten_operation::copy;
        break;
    case straighten_operation::copy:
        out_[copied_] = kept_[copied_];
        if (++copied_ == out_.size()) {
            straightened_ = true;
            next_ = straighten_operation::done;
        }
        break;
    case straighten_operation::done:
        break;
    }
    return 1;
}

// The last waypoint and both ends of a hop, a drop or a stair to another level stay.
template <class Ground> bool straightening<Ground>::mandatory(std::size_t index) const noexcept {
    return index + 1 == raw_.size() || raw_[index].new_level || raw_[index + 1].new_level;
}

template <class Ground> void straightening<Ground>::start_anchor() noexcept {
    // The next waypoint is a raw search edge and is kept unchecked. Shortcuts start one past it.
    best_ = next_anchor_;
    candidate_ = next_anchor_ + 1;
    select_candidate();
}

template <class Ground> void straightening<Ground>::select_candidate() noexcept {
    next_ =
        candidate_ < raw_.size() && anchor_known_ ? straighten_operation::candidate : straighten_operation::keep_anchor;
}

template <class Ground> void straightening<Ground>::test_candidate() {
    // While the waypoint before it may go, the candidate is walked to on the level of the anchor.
    const auto feet = mandatory(best_) ? std::nullopt : feet_of(raw_[candidate_]);
    bool may_go = feet.has_value();
    if constexpr (!Ground::whole_map)
        may_go = may_go && ground_->supported({anchor_feet_, *feet});
    if (!may_go) {
        next_ = straighten_operation::keep_anchor;
        return;
    }
    candidate_feet_ = *feet;
    start_guard(line::centre, anchor_feet_, candidate_feet_);
}

template <class Ground> void straightening<Ground>::start_guard(line side, khaoz_nav_vector from, khaoz_nav_vector to) {
    line_ = side;
    guard_.emplace(*ground_, khaoz_nav_segment{from, to}, true);
    next_ = straighten_operation::segment;
}

template <class Ground> uint32_t straightening<Ground>::test_segment(uint32_t columns) {
    if (!guard_)
        return 0;
    const auto taken = guard_->step(columns);
    if (guard_->next() != operation::done)
        return taken;
    if (!guard_->accepted()) {
        next_ = straighten_operation::keep_anchor;
        return taken;
    }
    switch (line_) {
    case line::centre:
        next_ = straighten_operation::side_offsets;
        break;
    case line::plus:
        start_guard(line::minus, offset(anchor_feet_, -offset_x_, -offset_z_),
                    offset(candidate_feet_, -offset_x_, -offset_z_));
        break;
    case line::minus:
        accept_candidate();
        break;
    }
    return taken;
}

template <class Ground> void straightening<Ground>::start_sides() {
    const double dx = static_cast<double>(candidate_feet_.x) - anchor_feet_.x;
    const double dz = static_cast<double>(candidate_feet_.z) - anchor_feet_.z;
    const double length = std::sqrt(dx * dx + dz * dz);
    if (length == 0.0) {
        accept_candidate();
        return;
    }
    const auto cell_size = ground_->axes(raw_[candidate_].cell).x.size;
    const double scale = static_cast<double>(side_offset_cells) * static_cast<double>(cell_size) / length;
    offset_x_ = -dz * scale;
    offset_z_ = dx * scale;
    start_guard(line::plus, offset(anchor_feet_, offset_x_, offset_z_), offset(candidate_feet_, offset_x_, offset_z_));
}

template <class Ground> void straightening<Ground>::accept_candidate() noexcept {
    best_ = candidate_++;
    select_candidate();
}

template <class Ground> void straightening<Ground>::keep_anchor() {
    const auto& waypoint = raw_[best_];
    kept_.push_back(waypoint);
    next_anchor_ = best_ + 1;
    const auto feet = feet_of(waypoint);
    anchor_known_ = feet.has_value();
    if (feet)
        anchor_feet_ = *feet;
    if (next_anchor_ < raw_.size())
        start_anchor();
    else
        next_ = kept_.size() != raw_.size() ? straighten_operation::allocate : straighten_operation::done;
}

template class straightening<map_ground>;
template class straightening<world_ground>;

} // namespace khaoz::worlddata::nav
