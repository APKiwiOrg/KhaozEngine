#pragma once

// What only a point question of a plain map does. Only search.cpp, which instantiates the search, includes it.

#include "search.hpp"

namespace khaoz::worlddata::nav {

template <class Ground>
void basic_search<Ground>::begin_rings()
    requires Ground::whole_map
{
    if (plain_.rings.emplace(ground_.rings(endpoint(), levels_[endpoint_], request_.snap_radius)).done())
        finish();
}

template <class Ground>
uint64_t basic_search<Ground>::snap_rings(uint64_t most)
    requires Ground::whole_map
{
    if (!plain_.rings)
        return 1;
    auto& rings = *plain_.rings;
    const auto taken = rings.step(most);
    if (!rings.done())
        return taken;
    if (!rings.found()) {
        finish();
        return taken;
    }
    const auto point = endpoint();
    // Only a goal whose own cell won keeps its exact position.
    const auto place = endpoint_ != 0 && rings.own_cell() ? ground_point{point.x, point.z} : rings.center();
    (endpoint_ == 0 ? plain_.start : plain_.goal) = place;
    const auto layer = levels_[endpoint_];
    const auto cell = ground_.owner().layer_at(layer)->managed_cell_of(place.x, place.z);
    arrive({layer, cell.x, cell.z});
    return taken;
}

// A point goal in sight of the start needs no search. A link cheaper than its length could still be shorter.
template <class Ground>
void basic_search<Ground>::look_at_goal()
    requires Ground::whole_map
{
    if (!ground_.plain() || ground_.owner().bound->scale() != 1.0 || levels_[0] != levels_[1]) {
        begin_certificate();
        return;
    }
    plain_.line.emplace(*ground_.owner().layer_at(levels_[0]), request_.radius, sight_ends{plain_.start, plain_.goal});
    if (plain_.line->done())
        go_straight();
    else
        phase_ = search_phase::sight;
}

template <class Ground>
uint64_t basic_search<Ground>::sight(uint64_t most)
    requires Ground::whole_map
{
    if (!plain_.line)
        return 1;
    auto& line = *plain_.line;
    const auto taken = line.step(most);
    if (!line.done())
        return taken;
    if (line.clear())
        go_straight();
    else
        begin_certificate();
    return taken;
}

template <class Ground>
void basic_search<Ground>::go_straight()
    requires Ground::whole_map
{
    const auto& goal = workspace_.members_.front().cell;
    workspace_.route_.push_back({goal, plain_.goal.x, plain_.goal.z, incoming_edge::walk});
    answer_.raw_count = 1;
    answer_.price = world_distance(plain_.start, plain_.goal);
    finish(search_status::complete);
}

template <class Ground>
void basic_search<Ground>::begin_pull()
    requires Ground::whole_map
{
    plain_.pull.begin(ground_.owner(), request_.radius, workspace_.decoded_,
                      reached_ ? std::optional(plain_.goal) : std::nullopt, workspace_.route_);
    phase_ = search_phase::pull_run;
}

template <class Ground>
uint64_t basic_search<Ground>::pull(uint64_t most)
    requires Ground::whole_map
{
    const auto taken = plain_.pull.step(most);
    switch (plain_.pull.next()) {
    case pull_operation::run:
        phase_ = search_phase::pull_run;
        break;
    case pull_operation::line:
        phase_ = search_phase::pull_line;
        break;
    case pull_operation::cell:
        phase_ = search_phase::pull_cell;
        break;
    case pull_operation::done:
        answer_.pulled = plain_.pull.shortened();
        finish(reached_ ? search_status::complete : search_status::partial);
        break;
    }
    return taken;
}

} // namespace khaoz::worlddata::nav
