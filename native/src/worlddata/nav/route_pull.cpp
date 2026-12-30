#include "route_pull.hpp"

namespace khaoz::worlddata::nav {

void route_pull::begin(const map& owner, float radius, std::span<const raw_waypoint> chain,
                       std::optional<ground_point> goal, std::vector<raw_waypoint>& out) {
    map_ = &owner;
    radius_ = radius;
    chain_ = chain;
    goal_ = goal;
    out_ = &out;
    line_.reset();
    run_start_ = run_end_ = 0;
    shortened_ = false;
    next_ = pull_operation::run;
}

uint64_t route_pull::step(uint64_t cells) {
    uint64_t taken = 1;
    switch (next_) {
    case pull_operation::run:
        taken = extend_run(cells);
        break;
    case pull_operation::line:
        start_line();
        break;
    case pull_operation::cell:
        if (line_) {
            taken = line_->step(cells);
            if (line_->done())
                judge_line();
        }
        break;
    case pull_operation::done:
        break;
    }
    return taken;
}

uint64_t route_pull::extend_run(uint64_t cells) {
    for (uint64_t taken = 1;; ++taken) {
        if (run_end_ + 1 == chain_.size() || chain_[run_end_ + 1].incoming != incoming_edge::walk) {
            open_run();
            return taken;
        }
        ++run_end_;
        if (taken == cells)
            return taken;
    }
}

void route_pull::open_run() {
    const bool drops_at_once = run_end_ == 0 && chain_.size() > 1 && chain_[1].incoming == incoming_edge::drop;
    if (run_start_ != 0 || drops_at_once)
        out_->push_back(chain_[run_start_]);
    anchor_ = run_start_;
    select_line();
}

void route_pull::select_line() {
    if (anchor_ < run_end_) {
        candidate_ = run_end_;
        next_ = pull_operation::line;
        return;
    }
    run_start_ = ++run_end_;
    next_ = run_start_ < chain_.size() ? pull_operation::run : pull_operation::done;
    if (next_ == pull_operation::done)
        end_at_goal();
}

void route_pull::start_line() {
    // The neighbour stays whether it is in sight or not.
    if (candidate_ == anchor_ + 1) {
        keep(candidate_);
        return;
    }
    line_.emplace(*map_->layer_at(chain_[run_start_].cell.layer), radius_, sight_ends{at(anchor_), at(candidate_)});
    next_ = pull_operation::cell;
    if (line_->done())
        judge_line();
}

void route_pull::judge_line() {
    if (line_ && line_->clear()) {
        keep(candidate_);
        return;
    }
    --candidate_;
    next_ = pull_operation::line;
}

void route_pull::keep(std::size_t index) {
    out_->push_back(chain_[index]);
    shortened_ |= index > anchor_ + 1;
    anchor_ = index;
    select_line();
}

// The exact goal takes the last waypoint's place. A drop keeps its landing, and the goal follows it.
void route_pull::end_at_goal() {
    if (!goal_)
        return;
    const raw_waypoint end{chain_.back().cell, goal_->x, goal_->z, incoming_edge::walk};
    if (out_->empty()) {
        out_->push_back(end);
        return;
    }
    auto& last = out_->back();
    if (last.incoming != incoming_edge::drop) {
        last.x = goal_->x;
        last.z = goal_->z;
    } else if (ground_point{last.x, last.z} != *goal_) {
        out_->push_back(end);
    }
}

} // namespace khaoz::worlddata::nav
