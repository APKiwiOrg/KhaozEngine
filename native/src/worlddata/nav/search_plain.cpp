#include "search.hpp"

namespace khaoz::worlddata::nav {

// A point goal in sight of the start needs no search. A link cheaper than its length could still be shorter.
void ground_search::look_at_goal() {
    if (!plain_ || view_.owner->bound->scale() != 1.0 || endpoint_layers_[0] != endpoint_layers_[1]) {
        begin_certificate();
        return;
    }
    line_.emplace(*view_.owner->layer_at(endpoint_layers_[0]), request_.radius, sight_ends{start_point_, goal_point_});
    if (line_->done())
        go_straight();
    else
        phase_ = search_phase::sight;
}

uint64_t ground_search::sight(uint64_t most) {
    if (!line_)
        return 1;
    const auto taken = line_->step(most);
    if (!line_->done())
        return taken;
    if (line_->clear())
        go_straight();
    else
        begin_certificate();
    return taken;
}

void ground_search::go_straight() {
    const auto& goal = workspace_.members_.front().cell;
    workspace_.route_.push_back({goal, goal_point_.x, goal_point_.z, incoming_edge::walk});
    answer_.raw_count = 1;
    answer_.price = world_distance(start_point_, goal_point_);
    finish(search_status::complete);
}

void ground_search::begin_pull() {
    pull_.begin(*view_.owner, request_.radius, workspace_.decoded_,
                reached_ ? std::optional(goal_point_) : std::nullopt, workspace_.route_);
    phase_ = search_phase::pull_run;
}

uint64_t ground_search::pull(uint64_t most) {
    const auto taken = pull_.step(most);
    switch (pull_.next()) {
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
        answer_.pulled = pull_.shortened();
        finish(reached_ ? search_status::complete : search_status::partial);
        break;
    }
    return taken;
}

} // namespace khaoz::worlddata::nav
