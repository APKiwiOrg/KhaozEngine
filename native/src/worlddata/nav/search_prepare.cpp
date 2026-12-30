#include "footprint_geometry.hpp"
#include "search.hpp"

#include <algorithm>
#include <cmath>
#include <limits>
#include <tuple>

namespace khaoz::worlddata::nav {
namespace {

bool ordered(node a, node b) noexcept { return std::tie(a.layer, a.z, a.x) < std::tie(b.layer, b.z, b.x); }

} // namespace

void ground_search::begin(const view& selected, const search_request& request) {
    workspace_.reset();
    view_ = selected;
    request_ = request;
    answer_ = {};
    phase_ = search_phase::done;
    baked_ = view_.owner->kind == map_kind::baked;
    plain_ = view_.owner->kind == map_kind::plain;
    judges_targets_ = plain_ || view_.areas != 0;
    nan_members_ = false;
    if (baked_ && !view_.owner->bound->shared_frame()) {
        refuse(search_state::unsupported_frame);
        return;
    }
    // Without a footprint nothing else judges a point, and the managed grid names a cell for any of them.
    if (baked_ && !finite(request.start)) {
        refuse(search_state::invalid_start);
        return;
    }
    if (!valid_goal(request.goal) && (baked_ || request.goal.kind != goal_kind::point)) {
        refuse(search_state::invalid_goal);
        return;
    }
    if (view_.owner->layers.empty()) {
        finish();
        return;
    }

    member_index_ = 0;
    constexpr auto lowest = std::numeric_limits<int>::lowest();
    constexpr auto highest = std::numeric_limits<int>::max();
    member_bounds_ = {highest, lowest, highest, lowest};
    reached_ = false;
    answer_.state = search_state::work_limit;
    if (request.goal.kind == goal_kind::cells) {
        workspace_.selected_.assign(request.goal.cells.begin(), request.goal.cells.end());
        std::ranges::sort(workspace_.selected_, ordered);
        request_.goal.cells = workspace_.selected_;
        chosen_ = 0;
        if (baked_) {
            if (workspace_.selected_.empty())
                finish();
            else
                phase_ = search_phase::member;
            return;
        }
    }
    if (request.goal.kind != goal_kind::point &&
        std::ranges::any_of(view_.owner->layers, [](const layer& grid) { return !grid.has_surfaces; })) {
        refuse(search_state::invalid_goal);
        return;
    }
    begin_endpoints();
}

void ground_search::begin_endpoints() {
    endpoint_ = 0;
    endpoint_layers_ = {};
    layer_index_ = 0;
    layer_probe_ = layer_probe::surface;
    layer_distance_ = std::numeric_limits<float>::infinity();
    if (view_.owner->layers.size() == 1)
        begin_snap();
    else
        phase_ = search_phase::layer;
}

const layer& ground_search::grid(node cell) const noexcept { return *view_.owner->layer_at(cell.layer); }

khaoz_nav_vector ground_search::feet(node cell) const noexcept { return grid(cell).feet(cell.x, cell.z); }

bool ground_search::allowed(node cell) const noexcept {
    const auto* layer = view_.owner->layer_at(cell.layer);
    const auto* page = layer ? layer->page_at(cell.x, cell.z) : nullptr;
    if (!page)
        return false;
    const auto offset = page::offset(cell.x, cell.z);
    const auto& state = page->cells[offset];
    if (plain_)
        return state.passable(layer->grid.cell_size, request_.radius);
    return state.accepted && (view_.areas == 0 || !view_.refused(*page, offset).cell);
}

void ground_search::probe_layer() {
    const auto point = endpoint_ == 0 ? request_.start : request_.goal.anchor;
    const auto& layer = view_.owner->layers[layer_index_];
    const auto& band = layer.grid;
    float height = std::numeric_limits<float>::quiet_NaN();
    if (layer_probe_ == layer_probe::surface && layer.has_surfaces) {
        const auto cell = layer.managed_cell_of(point.x, point.z);
        height = layer.cell(cell.x, cell.z).resting;
    } else if (layer_probe_ == layer_probe::band && point.y >= band.y_min && point.y <= band.y_max) {
        endpoint_layers_[endpoint_] = static_cast<int32_t>(layer_index_);
        next_endpoint();
        return;
    } else if (layer_probe_ == layer_probe::center && std::isfinite(band.y_min) && std::isfinite(band.y_max)) {
        height = (band.y_min + band.y_max) * 0.5F;
    }
    const float distance = std::abs(point.y - height);
    if (distance < layer_distance_) {
        layer_distance_ = distance;
        endpoint_layers_[endpoint_] = static_cast<int32_t>(layer_index_);
    }
    if (++layer_index_ != view_.owner->layers.size())
        return;
    if (layer_probe_ == layer_probe::center || std::isfinite(layer_distance_)) {
        next_endpoint();
        return;
    }
    layer_index_ = 0;
    layer_probe_ = layer_probe_ == layer_probe::surface ? layer_probe::band : layer_probe::center;
}

void ground_search::next_endpoint() {
    if (endpoint_ == 0 && request_.goal.kind == goal_kind::point) {
        endpoint_ = 1;
        layer_index_ = 0;
        layer_probe_ = layer_probe::surface;
        layer_distance_ = std::numeric_limits<float>::infinity();
        return;
    }
    endpoint_ = 0;
    begin_snap();
}

void ground_search::arrive(node cell) {
    if (endpoint_ != 0) {
        add_member(cell, feet(cell));
        look_at_goal();
        return;
    }
    start_ = cell;
    if (request_.goal.kind == goal_kind::point) {
        endpoint_ = 1;
        begin_snap();
    } else if (lists_cells()) {
        begin_certificate();
    } else {
        member_cell_.layer = 0;
        phase_ = search_phase::member_box;
    }
}

void ground_search::member_box() {
    const auto bounds = goal_bounds(grid(member_cell_), request_.goal.anchor, request_.goal.extent);
    if (bounds.x0 <= bounds.x1 && bounds.z0 <= bounds.z1)
        workspace_.boxes_.push_back({member_cell_.layer, bounds});
    if (static_cast<std::size_t>(++member_cell_.layer) < view_.owner->layers.size())
        return;
    if (workspace_.boxes_.empty())
        end_members();
    else
        begin_member_box();
}

void ground_search::member() {
    const auto& goal = request_.goal;
    if (lists_cells()) {
        const auto cell = goal.cells[member_index_];
        if (!allowed(cell) || (member_index_ != 0 && cell == goal.cells[member_index_ - 1])) {
            refuse(search_state::invalid_goal);
            return;
        }
        add_member(cell, feet(cell));
        if (++member_index_ == goal.cells.size())
            begin_endpoints();
        return;
    }
    if (allowed(member_cell_)) {
        const auto position = feet(member_cell_);
        if (std::abs(static_cast<double>(position.x) - goal.anchor.x) <= goal.extent &&
            std::abs(static_cast<double>(position.z) - goal.anchor.z) <= goal.extent &&
            (goal.kind == goal_kind::cells ? next_chosen(member_cell_) : reaches(goal, position)))
            add_member(member_cell_, position);
    }
    if (member_cell_.x < member_box_.x1) {
        ++member_cell_.x;
    } else if (member_cell_.z < member_box_.z1) {
        ++member_cell_.z;
        member_cell_.x = member_box_.x0;
    } else {
        next_member_box();
    }
}

void ground_search::add_member(node cell, khaoz_nav_vector position) {
    workspace_.members_.push_back({cell, position});
    nan_members_ |= !finite(position);
    member_bounds_.x0 = std::min(member_bounds_.x0, cell.x);
    member_bounds_.x1 = std::max(member_bounds_.x1, cell.x);
    member_bounds_.z0 = std::min(member_bounds_.z0, cell.z);
    member_bounds_.z1 = std::max(member_bounds_.z1, cell.z);
}

void ground_search::begin_member_box() {
    const auto& box = workspace_.boxes_[member_index_];
    member_box_ = box.bounds;
    member_cell_ = {box.layer, box.bounds.x0, box.bounds.z0};
    phase_ = search_phase::member;
}

void ground_search::next_member_box() {
    if (++member_index_ < workspace_.boxes_.size())
        begin_member_box();
    else
        end_members();
}

// The boxes are walked in the order of the sorted list, so each chosen cell is met once or never.
bool ground_search::next_chosen(node cell) noexcept {
    const auto& cells = request_.goal.cells;
    if (chosen_ == cells.size() || cells[chosen_] != cell)
        return false;
    ++chosen_;
    return true;
}

void ground_search::end_members() {
    if (request_.goal.kind == goal_kind::cells && chosen_ != request_.goal.cells.size())
        refuse(search_state::invalid_goal);
    else if (workspace_.members_.empty())
        finish();
    else
        begin_certificate();
}

bool ground_search::is_goal(node cell) const noexcept {
    const auto& members = workspace_.members_;
    if (members.size() == 1)
        return members.front().cell == cell;
    const auto at = std::ranges::lower_bound(members, cell, ordered, &search_member::cell);
    return at != members.end() && at->cell == cell;
}

double ground_search::priority(node cell) const noexcept {
    const auto& bound = *view_.owner->bound;
    if (bound.shared_frame())
        return bound.priority(cell, {cell.layer, std::clamp(cell.x, member_bounds_.x0, member_bounds_.x1),
                                     std::clamp(cell.z, member_bounds_.z0, member_bounds_.z1)});
    if (bound.scale() == 0.0)
        return 0.0;
    const auto from = grid(cell).center(cell.x, cell.z);
    const auto& goal = request_.goal;
    if (goal.kind == goal_kind::point) {
        const auto& end = workspace_.members_.front().feet;
        return bound.scale() * world_distance(from, {end.x, end.z});
    }
    // No member lies outside the square around the anchor, so the way to its edge bounds the way to all of them.
    const double dx = std::max(std::abs(static_cast<double>(from.x) - goal.anchor.x) - goal.extent, 0.0);
    const double dz = std::max(std::abs(static_cast<double>(from.z) - goal.anchor.z) - goal.extent, 0.0);
    return bound.scale() * std::sqrt(dx * dx + dz * dz);
}

} // namespace khaoz::worlddata::nav
