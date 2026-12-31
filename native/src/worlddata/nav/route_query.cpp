#include "route_query.hpp"

#include <limits>

namespace khaoz::worlddata::nav {

template <class Ground> void ground_route<Ground>::begin(const selection& selected, const route_question& question) {
    abandon();
    question_ = question;
    // The search copies the list only when it starts, which can be calls later.
    cells_.clear();
    for (const auto& cell : question.cells)
        cells_.push_back({cell.layer, cell.x, cell.z});
    question_.search.goal.cells = cells_;
    question_.cells = {};
    result_ = {};
    state_ = route_state::running;
    if constexpr (Ground::whole_map) {
        if (!selected.owner->columns.present()) {
            begin_search(selected);
            return;
        }
    }
    ground_.select(selected, question.search.radius);
    if (ground_.empty()) {
        finish(route_state::finished);
        return;
    }
    endpoint_.emplace(ground_, question_.search.start);
    stage_ = stage::admit_start;
}

template <class Ground> uint64_t ground_route<Ground>::run(uint64_t quota, route_work* meter) {
    meter_ = meter;
    const auto limit = quota == 0 ? std::numeric_limits<uint64_t>::max() : quota;
    uint64_t spent = 0;
    bool more = true;
    while (more && stage_ != stage::done) {
        switch (stage_) {
        case stage::admit_start:
        case stage::admit_goal:
            more = endpoint_ && admit(*endpoint_, limit, spent);
            break;
        case stage::search:
            more = search_ && search(*search_, quota, spent);
            break;
        case stage::straighten:
            more = straighten(limit, spent);
            break;
        case stage::done:
            break;
        }
    }
    return spent;
}

template <class Ground> void ground_route<Ground>::abandon() noexcept {
    finish(route_state::idle);
    result_ = {};
}

template <class Ground> void ground_route<Ground>::finish(route_state state) noexcept {
    state_ = state;
    stage_ = stage::done;
    search_.reset();
    endpoint_.reset();
    straightening_.release();
    ground_ = {};
}

template <class Ground> std::size_t ground_route<Ground>::storage_bytes() const noexcept {
    return workspace_.storage_bytes() - sizeof(workspace_) + straightening_.storage_bytes() +
           cells_.capacity() * sizeof(node);
}

template <class Ground> void ground_route<Ground>::pay(charge next, uint32_t count, uint64_t& spent) noexcept {
    const auto units = static_cast<uint64_t>(count) * next.weight;
    spent += units;
    if (meter_)
        (*meter_)[next.kind] += units;
}

template <class Ground> bool ground_route<Ground>::waits() noexcept {
    if constexpr (!Ground::whole_map)
        if (const auto missing = ground_.lacking()) {
            result_.missing = *missing;
            finish(route_state::missing_block);
            return true;
        }
    return false;
}

template <class Ground>
bool ground_route<Ground>::admit(endpoint_request<Ground>& endpoint, uint64_t limit, uint64_t& spent) {
    const auto next = endpoint.next();
    if (next != operation::done) {
        const auto weight = work_weight(next);
        const auto count = affordable(weight, limit, spent);
        if (count == 0)
            return false;
        pay({weight, endpoint_work + static_cast<std::size_t>(next)}, endpoint.step(count), spent);
        return !waits();
    }
    if (!endpoint.result())
        finish(route_state::finished);
    else if (stage_ == stage::admit_start && question_.search.goal.kind == goal_kind::point) {
        endpoint_.emplace(ground_, question_.search.goal.anchor);
        stage_ = stage::admit_goal;
    } else {
        begin_search(ground_.selected());
    }
    return true;
}

template <class Ground> void ground_route<Ground>::begin_search(const selection& selected) {
    endpoint_.reset();
    search_.emplace(workspace_).begin(selected, question_.search);
    stage_ = stage::search;
}

template <class Ground>
bool ground_route<Ground>::search(basic_search<Ground>& search, uint64_t quota, uint64_t& spent) {
    search_work work{};
    spent += search.run(quota, meter_ ? &work : nullptr, spent);
    if (meter_)
        for (std::size_t kind = 0; kind < work.size(); ++kind)
            (*meter_)[kind] += work[kind];
    const auto found = search.result();
    if (found.state == search_state::work_limit)
        return false;
    if (found.state == search_state::missing_block) {
        result_.missing = found.missing;
        finish(route_state::missing_block);
        return true;
    }
    if (found.state != search_state::ready) {
        const bool cells = question_.search.goal.kind == goal_kind::cells;
        finish(cells ? route_state::invalid_cells : route_state::invalid_goal);
        return true;
    }
    result_ = {found.status, found.price, found.expanded, found.raw_count, found.certified,
               found.pulled, {},          found.route};
    if (!question_.straighten || found.status == search_status::unreachable) {
        finish(route_state::finished);
        return true;
    }
    straightening_.begin(ground_, question_.search.start, found.route);
    stage_ = stage::straighten;
    return true;
}

template <class Ground> bool ground_route<Ground>::straighten(uint64_t limit, uint64_t& spent) {
    const auto next = straightening_.next();
    if (next == straighten_operation::done) {
        result_.route = straightening_.route();
        result_.straightened = straightening_.straightened();
        finish(route_state::finished);
        return true;
    }
    const bool guard = next == straighten_operation::segment;
    const auto weight = guard ? work_weight(straightening_.next_guard()) : work_weight(next);
    const auto kind = guard ? endpoint_work + static_cast<std::size_t>(straightening_.next_guard())
                            : straightening_work + static_cast<std::size_t>(next);
    const auto count = affordable(weight, limit, spent);
    if (count == 0)
        return false;
    pay({weight, kind}, straightening_.step(count), spent);
    return !waits();
}

template class ground_route<map_ground>;
template class ground_route<world_ground>;

void route_query::begin(const view& selected, const route_question& question) {
    if (in_world_)
        world_->abandon();
    in_world_ = false;
    map_.begin(selected, question);
}

void route_query::begin(const world_view& selected, const route_question& question) {
    if (!world_)
        world_ = std::make_unique<ground_route<world_ground>>();
    map_.abandon();
    in_world_ = true;
    world_->begin(selected, question);
}

uint64_t route_query::run(uint64_t quota) { return in_world_ ? world_->run(quota, meter_) : map_.run(quota, meter_); }

void route_query::abandon() noexcept {
    map_.abandon();
    if (world_)
        world_->abandon();
}

route_state route_query::state() const noexcept { return in_world_ ? world_->state() : map_.state(); }

const route_result& route_query::result() const noexcept { return in_world_ ? world_->result() : map_.result(); }

std::size_t route_query::storage_bytes() const noexcept {
    return sizeof(*this) + map_.storage_bytes() + (world_ ? sizeof(*world_) + world_->storage_bytes() : 0);
}

} // namespace khaoz::worlddata::nav
