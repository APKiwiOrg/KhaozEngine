#include "straightening.hpp"

#include <cmath>

namespace khaoz::worlddata::nav {
namespace {

// Just under half a cell keeps a side line off the cell boundary, so an axis-aligned segment judges both sides alike
// while an oblique one still enters both neighbour rows where the body can.
constexpr float side_offset_cells = 0.499F;

bool is_walk(const raw_waypoint& waypoint) noexcept {
    return waypoint.incoming == incoming_edge::walk || waypoint.incoming == incoming_edge::stair;
}

bool same_layer(int32_t first, int32_t second) noexcept { return first == second; }

khaoz_nav_vector offset(khaoz_nav_vector feet, double x, double z) noexcept {
    return {static_cast<float>(feet.x + x), feet.y, static_cast<float>(feet.z + z)};
}

} // namespace

void straightening::begin(const view& selected, khaoz_nav_vector start, int32_t start_layer,
                          std::span<const raw_waypoint> raw) {
    view_ = selected;
    start_ = start;
    start_layer_ = start_layer;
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
    anchor_layer_ = start_layer;
    anchor_feet_ = start;
    anchor_known_ = true;
    next_ = straighten_operation::validate_feet;
}

void straightening::release() noexcept {
    guard_.reset();
    view_ = {};
}

std::size_t straightening::storage_bytes() const noexcept {
    return (kept_.capacity() + out_.capacity()) * sizeof(raw_waypoint);
}

uint32_t straightening::step(uint32_t columns) {
    switch (next_) {
    case straighten_operation::validate_feet: {
        khaoz_nav_vector feet{};
        if (!feet_of(raw_[validation_], feet))
            next_ = straighten_operation::done;
        else if (++validation_ == raw_.size())
            start_anchor();
        break;
    }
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

// A waypoint on a heightless or blocked cell has no feet to check, so no shortcut reaches or leaves it.
bool straightening::feet_of(const raw_waypoint& waypoint, khaoz_nav_vector& feet) const noexcept {
    const auto* grid = view_.owner->layer_at(waypoint.cell.layer);
    if (!grid || !std::isfinite(waypoint.x) || !std::isfinite(waypoint.z))
        return false;
    const auto cell = grid->cell_of(waypoint.x, waypoint.z);
    if (!cell)
        return false;
    const auto state = grid->cell(cell->x, cell->z);
    if (state.clearance == 0 || !std::isfinite(state.resting))
        return false;
    feet = {waypoint.x, state.resting, waypoint.z};
    return true;
}

// The last waypoint and both ends of a hop, a drop or a layer change stay.
bool straightening::mandatory(std::size_t index) const noexcept {
    if (index + 1 == raw_.size() || !is_walk(raw_[index]))
        return true;
    const auto layer = raw_[index].cell.layer;
    const auto previous = index == 0 ? start_layer_ : raw_[index - 1].cell.layer;
    return !same_layer(layer, previous) || !is_walk(raw_[index + 1]) || !same_layer(raw_[index + 1].cell.layer, layer);
}

void straightening::start_anchor() noexcept {
    // The next waypoint is a raw search edge and is kept unchecked. Shortcuts start one past it.
    best_ = next_anchor_;
    candidate_ = next_anchor_ + 1;
    select_candidate();
}

void straightening::select_candidate() noexcept {
    next_ =
        candidate_ < raw_.size() && anchor_known_ ? straighten_operation::candidate : straighten_operation::keep_anchor;
}

void straightening::test_candidate() {
    if (mandatory(best_) || !is_walk(raw_[candidate_]) || !same_layer(raw_[candidate_].cell.layer, anchor_layer_) ||
        !feet_of(raw_[candidate_], candidate_feet_)) {
        next_ = straighten_operation::keep_anchor;
        return;
    }
    start_guard(line::centre, anchor_feet_, candidate_feet_);
}

void straightening::start_guard(line side, khaoz_nav_vector from, khaoz_nav_vector to) {
    line_ = side;
    guard_.emplace(view_, khaoz_nav_segment{from, to}, true);
    next_ = straighten_operation::segment;
}

uint32_t straightening::test_segment(uint32_t columns) {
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

void straightening::start_sides() {
    const double dx = static_cast<double>(candidate_feet_.x) - anchor_feet_.x;
    const double dz = static_cast<double>(candidate_feet_.z) - anchor_feet_.z;
    const double length = std::sqrt(dx * dx + dz * dz);
    if (length == 0.0) {
        accept_candidate();
        return;
    }
    const auto cell_size = view_.owner->layer_at(anchor_layer_)->grid.cell_size;
    const double scale = static_cast<double>(side_offset_cells) * static_cast<double>(cell_size) / length;
    offset_x_ = -dz * scale;
    offset_z_ = dx * scale;
    start_guard(line::plus, offset(anchor_feet_, offset_x_, offset_z_), offset(candidate_feet_, offset_x_, offset_z_));
}

void straightening::accept_candidate() noexcept {
    best_ = candidate_++;
    select_candidate();
}

void straightening::keep_anchor() {
    const auto& waypoint = raw_[best_];
    kept_.push_back(waypoint);
    next_anchor_ = best_ + 1;
    anchor_known_ = feet_of(waypoint, anchor_feet_);
    anchor_layer_ = waypoint.cell.layer;
    if (next_anchor_ < raw_.size())
        start_anchor();
    else
        next_ = kept_.size() != raw_.size() ? straighten_operation::allocate : straighten_operation::done;
}

} // namespace khaoz::worlddata::nav
