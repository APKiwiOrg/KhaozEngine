#pragma once

// The part of basic_search before its first cell: the ends of the question and the cells of its goal. Only search.cpp,
// which instantiates the search, includes it.

#include "search.hpp"

#include <algorithm>
#include <cmath>
#include <limits>

namespace khaoz::worlddata::nav {

template <class Ground> void basic_search<Ground>::begin(const selection& selected, const search_request& request) {
    workspace_.reset();
    if constexpr (Ground::whole_map) {
        ground_.select(selected, request.radius);
    } else {
        auto taking = selected;
        if (!taking.reads) {
            workspace_.reads_.begin(request.block_limit, request.close_missing);
            taking.reads = &workspace_.reads_;
        }
        ground_.select(taking, request.radius);
    }
    request_ = request;
    answer_ = {};
    phase_ = search_phase::done;
    nan_members_ = false;
    if (const auto refusal = ground_.refusal(request); refusal != search_state::ready) {
        refuse(refusal);
        return;
    }
    if (ground_.empty()) {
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
        std::ranges::sort(workspace_.selected_, Ground::before);
        request_.goal.cells = workspace_.selected_;
        chosen_ = 0;
        if (lists_cells()) {
            if (!workspace_.selected_.empty())
                phase_ = search_phase::member;
            else if (draws_near())
                begin_endpoints();
            else
                finish();
            return;
        }
    }
    begin_endpoints();
}

template <class Ground> bool basic_search<Ground>::draws_near() {
    if constexpr (Ground::whole_map) {
        return false;
    } else {
        const auto& goal = request_.goal;
        const auto place = ground_.closed_goal(goal);
        if (place)
            add_member(*place, goal.anchor);
        return place.has_value();
    }
}

template <class Ground> void basic_search<Ground>::begin_endpoints() {
    levels_ = {};
    probe_from(0);
}

// A point with one level to choose from needs no probe.
template <class Ground> void basic_search<Ground>::probe_from(unsigned end) {
    const unsigned ends = request_.goal.kind == goal_kind::point ? 2 : 1;
    for (endpoint_ = end; endpoint_ < ends; ++endpoint_)
        if (!ground_.one_level(endpoint())) {
            probe_.begin();
            phase_ = search_phase::layer;
            return;
        }
    endpoint_ = 0;
    begin_snap();
}

template <class Ground> void basic_search<Ground>::probe_level() {
    if (!probe_.step(ground_, endpoint()) || waits())
        return;
    levels_[endpoint_] = probe_.level();
    probe_from(endpoint_ + 1);
}

template <class Ground> void basic_search<Ground>::begin_snap() {
    phase_ = search_phase::snap;
    if constexpr (Ground::whole_map)
        if (ground_.plain())
            begin_rings();
}

template <class Ground> uint64_t basic_search<Ground>::snap(uint64_t most) {
    if constexpr (Ground::whole_map)
        if (ground_.plain())
            return snap_rings(most);
    const auto cell = ground_.snapped(endpoint(), levels_[endpoint_], endpoint_ == 0);
    if (waits())
        return 1;
    if (cell)
        arrive(*cell);
    else if (endpoint_ != 0 && draws_near())
        begin_certificate();
    else
        finish();
    return 1;
}

template <class Ground> void basic_search<Ground>::arrive(node cell) {
    if (endpoint_ != 0) {
        add_member(cell, ground_.feet(cell));
        if constexpr (Ground::whole_map)
            look_at_goal();
        else
            begin_certificate();
        return;
    }
    start_ = cell;
    if (request_.goal.kind == goal_kind::point) {
        endpoint_ = 1;
        if (request_.goal_closed && draws_near())
            begin_certificate();
        else
            begin_snap();
    } else if (lists_cells()) {
        begin_certificate();
    } else {
        member_cell_.layer = 0;
        phase_ = search_phase::member_box;
    }
}

template <class Ground> void basic_search<Ground>::member_box() {
    const auto bounds = ground_.region(member_cell_.layer, request_.goal.anchor, request_.goal.extent);
    if (bounds.x0 <= bounds.x1 && bounds.z0 <= bounds.z1)
        workspace_.boxes_.push_back({member_cell_.layer, bounds});
    if (++member_cell_.layer < ground_.sheet_count())
        return;
    if (workspace_.boxes_.empty())
        end_members();
    else
        begin_member_box();
}

template <class Ground> void basic_search<Ground>::member() {
    const auto& goal = request_.goal;
    if (lists_cells()) {
        const auto cell = goal.cells[member_index_];
        const bool allowed = ground_.allowed(cell);
        if (waits())
            return;
        if (!allowed || (member_index_ != 0 && cell == goal.cells[member_index_ - 1])) {
            refuse(search_state::invalid_goal);
            return;
        }
        add_member(cell, ground_.feet(cell));
        if (++member_index_ == goal.cells.size())
            begin_endpoints();
        return;
    }
    // The region reaches beyond the square, where a block that is not loaded says nothing about the answer.
    bool looks = true;
    if constexpr (!Ground::whole_map)
        looks = ground_.inside(member_cell_, goal.anchor, goal.extent);
    if (looks)
        ground_.for_open(member_cell_, [&](node cell, khaoz_nav_vector feet) {
            if (in_square(feet, goal.anchor, goal.extent) &&
                (goal.kind == goal_kind::cells ? next_chosen(cell) : reaches(goal, feet)))
                add_member(cell, feet);
        });
    if (waits())
        return;
    if (member_cell_.x < member_box_.x1) {
        ++member_cell_.x;
    } else if (member_cell_.z < member_box_.z1) {
        ++member_cell_.z;
        member_cell_.x = member_box_.x0;
    } else {
        next_member_box();
    }
}

template <class Ground> void basic_search<Ground>::add_member(node cell, khaoz_nav_vector feet) {
    workspace_.members_.push_back({cell, feet});
    nan_members_ |= !ground_.measurable(feet);
    member_bounds_.x0 = std::min(member_bounds_.x0, cell.x);
    member_bounds_.x1 = std::max(member_bounds_.x1, cell.x);
    member_bounds_.z0 = std::min(member_bounds_.z0, cell.z);
    member_bounds_.z1 = std::max(member_bounds_.z1, cell.z);
}

template <class Ground> void basic_search<Ground>::begin_member_box() {
    const auto& box = workspace_.boxes_[member_index_];
    member_box_ = box.bounds;
    member_cell_ = {box.sheet, box.bounds.x0, box.bounds.z0};
    phase_ = search_phase::member;
}

template <class Ground> void basic_search<Ground>::next_member_box() {
    if (++member_index_ < workspace_.boxes_.size())
        begin_member_box();
    else
        end_members();
}

// The boxes are walked in the order of the sorted list, so each chosen cell is met once or never.
template <class Ground> bool basic_search<Ground>::next_chosen(node cell) noexcept {
    const auto& cells = request_.goal.cells;
    if (chosen_ == cells.size() || cells[chosen_] != cell)
        return false;
    ++chosen_;
    return true;
}

template <class Ground> void basic_search<Ground>::end_members() {
    if (request_.goal.kind == goal_kind::cells && chosen_ != request_.goal.cells.size())
        refuse(search_state::invalid_goal);
    else if (workspace_.members_.empty() && !draws_near())
        finish();
    else
        begin_certificate();
}

template <class Ground>
std::optional<node> basic_search<Ground>::start_cell(const Ground& ground, khaoz_nav_vector feet,
                                                     float snap_radius) noexcept {
    typename Ground::level_probe probe;
    if (!ground.one_level(feet))
        while (!probe.step(ground, feet)) {
        }
    if constexpr (Ground::whole_map)
        if (ground.plain())
            return ground.nearest_open(feet, probe.level(), snap_radius);
    return ground.snapped(feet, probe.level(), true);
}

} // namespace khaoz::worlddata::nav
