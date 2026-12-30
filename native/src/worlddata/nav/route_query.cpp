#include "route_query.hpp"

#include <limits>

namespace khaoz::worlddata::nav {

void route_query::begin(std::shared_ptr<const view> selected, const route_question& question) {
    abandon();
    view_ = std::move(selected);
    question_ = question;
    // The search copies the list only when it starts, which can be calls later.
    cells_.clear();
    for (const auto& cell : question.cells)
        cells_.push_back({cell.layer, cell.x, cell.z});
    question_.search.goal.cells = cells_;
    question_.cells = {};
    result_ = {};
    state_ = route_state::running;
    if (view_->owner->layers.empty()) {
        finish(route_state::finished);
        return;
    }
    if (!view_->owner->columns.present()) {
        begin_search();
        return;
    }
    endpoint_.emplace(*view_, question_.search.start);
    stage_ = stage::admit_start;
}

uint64_t route_query::run(uint64_t quota) {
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

void route_query::abandon() noexcept {
    finish(route_state::idle);
    result_ = {};
}

void route_query::finish(route_state state) noexcept {
    state_ = state;
    stage_ = stage::done;
    search_.reset();
    endpoint_.reset();
    straightening_.release();
    view_.reset();
}

std::size_t route_query::storage_bytes() const noexcept {
    return sizeof(*this) - sizeof(workspace_) + workspace_.storage_bytes() + straightening_.storage_bytes() +
           cells_.capacity() * sizeof(node);
}

void route_query::pay(charge next, uint32_t count, uint64_t& spent) noexcept {
    const auto units = static_cast<uint64_t>(count) * next.weight;
    spent += units;
    if (meter_)
        (*meter_)[next.kind] += units;
}

bool route_query::admit(endpoint_request& endpoint, uint64_t limit, uint64_t& spent) {
    const auto next = endpoint.next();
    if (next != operation::done) {
        const auto weight = work_weight(next);
        const auto count = affordable(weight, limit, spent);
        if (count == 0)
            return false;
        pay({weight, endpoint_work + static_cast<std::size_t>(next)}, endpoint.step(count), spent);
        return true;
    }
    if (!endpoint.result())
        finish(route_state::finished);
    else if (stage_ == stage::admit_start && question_.search.goal.kind == goal_kind::point) {
        endpoint_.emplace(*view_, question_.search.goal.anchor);
        stage_ = stage::admit_goal;
    } else {
        begin_search();
    }
    return true;
}

void route_query::begin_search() {
    endpoint_.reset();
    search_.emplace(workspace_).begin(*view_, question_.search);
    stage_ = stage::search;
}

bool route_query::search(ground_search& search, uint64_t quota, uint64_t& spent) {
    search_work work{};
    spent += search.run(quota, meter_ ? &work : nullptr, spent);
    if (meter_)
        for (std::size_t kind = 0; kind < work.size(); ++kind)
            (*meter_)[kind] += work[kind];
    const auto found = search.result();
    if (found.state == search_state::work_limit)
        return false;
    if (found.state != search_state::ready) {
        const bool cells = question_.search.goal.kind == goal_kind::cells;
        finish(cells ? route_state::invalid_cells : route_state::invalid_goal);
        return true;
    }
    result_ = {found.status,    found.price,     found.expanded,
               found.raw_count, found.certified, found.route.size() < found.raw_count,
               found.route};
    if (!question_.straighten || found.status == search_status::unreachable) {
        finish(route_state::finished);
        return true;
    }
    straightening_.begin(*view_, question_.search.start, search.start_layer(), found.route);
    stage_ = stage::straighten;
    return true;
}

bool route_query::straighten(uint64_t limit, uint64_t& spent) {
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
    return true;
}

} // namespace khaoz::worlddata::nav
