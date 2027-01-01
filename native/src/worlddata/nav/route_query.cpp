#include "route_query.hpp"
#include "path_world_store.hpp"
#include "route_blocks.hpp"

#include <algorithm>
#include <bit>
#include <limits>
#include <tuple>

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
    start(selected);
}

template <class Ground> void ground_route<Ground>::start(const selection& selected) {
    result_ = {};
    state_ = route_state::running;
    if constexpr (Ground::whole_map) {
        if (!selected.owner->columns.present()) {
            begin_search(selected);
            return;
        }
        ground_.select(selected, question_.search.radius);
    } else {
        reads_.begin(question_.search.block_limit, question_.search.close_missing);
        ground_.select({selected.owner, selected.body, selected.areas, &reads_}, question_.search.radius);
        chosen_from_.clear();
        if (const auto& goal = question_.search.goal; goal.kind == goal_kind::cells)
            chosen_from_.note(*selected.owner,
                              ground_.inside(ground_.region(0, goal.anchor, goal.extent), goal.anchor, goal.extent));
    }
    if (ground_.empty()) {
        finish(route_state::finished);
        return;
    }
    endpoint_.emplace(ground_, question_.search.start);
    stage_ = stage::admit_start;
}

template <class Ground>
void ground_route<Ground>::take_list(const selection& selected, bool close_missing)
    requires(!Ground::whole_map)
{
    const bool holds =
        state_ == route_state::running || state_ == route_state::missing_block || state_ == route_state::finished;
    if (holds && !chosen_from_.same_in(*selected.owner)) {
        invalidate();
        return;
    }
    const bool closing = close_missing && !question_.search.close_missing;
    question_.search.close_missing |= close_missing;
    if (state_ == route_state::changed || (holds && closing)) {
        abandon();
        start(selected);
        return;
    }
    if (!holds)
        return;
    const bool newer = selected.owner != ground_.selected().owner;
    if (newer && !reads_.compatible(*selected.owner)) {
        invalidate();
        return;
    }
    auto taking = selected;
    taking.reads = &reads_;
    if (newer) {
        reads_.take_list(*selected.owner);
        ground_.take_list(taking);
        if (endpoint_)
            endpoint_->take_list();
        if (back_)
            back_->take_list();
        straightening_.take_list();
    } else {
        ground_.ask_again();
    }
    if (stage_ == stage::done) {
        state_ = route_state::finished;
        check_route();
        return;
    }
    if (stage_ == stage::search && search_)
        search_->rebind_list(taking);
    result_.missing = {};
    state_ = route_state::running;
}

template <class Ground>
void ground_route<Ground>::invalidate() noexcept
    requires(!Ground::whole_map)
{
    finish(route_state::changed);
    result_ = {};
}

namespace {
template <class T> auto bits(T value) noexcept { return std::bit_cast<std::array<std::byte, sizeof(T)>>(value); }

auto goal_values(const search_goal& goal) noexcept {
    return std::tuple(goal.kind, bits(goal.anchor), bits(goal.target), bits(goal.half_extents), bits(goal.extent),
                      bits(goal.range), bits(goal.target_radius), bits(goal.target_half_height), bits(goal.body_radius),
                      bits(goal.body_half_height), bits(goal.yaw_cosine), bits(goal.yaw_sine));
}
} // namespace

template <class Ground>
bool ground_route<Ground>::matches(const route_question& question) const noexcept
    requires(!Ground::whole_map)
{
    const auto& old = question_.search;
    const auto& new_request = question.search;
    return question_.straighten == question.straighten && bits(old.start) == bits(new_request.start) &&
           bits(old.radius) == bits(new_request.radius) && bits(old.snap_radius) == bits(new_request.snap_radius) &&
           old.cell_limit == new_request.cell_limit && old.block_limit == new_request.block_limit &&
           old.walk_only == new_request.walk_only && goal_values(old.goal) == goal_values(new_request.goal) &&
           std::ranges::equal(cells_, question.cells, [](node cell, const khaoz_nav_cell& asked) {
               return cell == node{asked.layer, asked.x, asked.z};
           });
}

template <class Ground> uint64_t ground_route<Ground>::run(uint64_t quota, route_work* meter) {
    if constexpr (!Ground::whole_map)
        if (state_ != route_state::running)
            return 0;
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
        case stage::go_back:
            more = back_ && go_back(*back_, limit, spent);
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
    if constexpr (!Ground::whole_map)
        result_.used_closed = reads_.used_closed();
    return spent;
}

template <class Ground> void ground_route<Ground>::answer() noexcept {
    finish(route_state::finished);
    if constexpr (!Ground::whole_map)
        check_route();
}

template <class Ground>
void ground_route<Ground>::check_route() noexcept
    requires(!Ground::whole_map)
{
    // A search that closes missing blocks keeps the footprint clear of them and nothing more.
    const auto reach = question_.search.close_missing ? route_reach::footprint : route_reach::rests;
    const auto& start = question_.search.start;
    auto missing = missing_under(ground_.world(), ground_.selected().body, start, result_.route, reach);
    if (!missing && result_.goes_back && !question_.search.close_missing)
        missing = missing_around(ground_.world(), ground_.selected().body, start);
    if (!missing)
        return;
    // It takes no step over one, so this one went after the step.
    if (question_.search.close_missing) {
        invalidate();
        return;
    }
    result_.missing = *missing;
    state_ = route_state::missing_block;
}

template <class Ground> void ground_route<Ground>::abandon() noexcept {
    finish(route_state::idle);
    result_ = {};
}

template <class Ground> void ground_route<Ground>::finish(route_state state) noexcept {
    state_ = state;
    if constexpr (!Ground::whole_map)
        result_.used_closed = reads_.used_closed();
    stage_ = stage::done;
    search_.reset();
    endpoint_.reset();
    back_.reset();
    place_.reset();
    straightening_.release();
    bool keeps_ground = false;
    if constexpr (!Ground::whole_map)
        keeps_ground = state == route_state::finished;
    if (!keeps_ground)
        ground_ = {};
}

template <class Ground> std::size_t ground_route<Ground>::storage_bytes() const noexcept {
    const auto block_storage = [&] {
        if constexpr (Ground::whole_map)
            return std::size_t{0};
        else
            return reads_.storage_bytes() + chosen_from_.storage_bytes();
    }();
    return workspace_.storage_bytes() - sizeof(workspace_) + straightening_.storage_bytes() +
           cells_.capacity() * sizeof(node) + block_storage;
}

template <class Ground> void ground_route<Ground>::pay(charge next, uint32_t count, uint64_t& spent) noexcept {
    const auto units = static_cast<uint64_t>(count) * next.weight;
    spent += units;
    if (meter_)
        (*meter_)[next.kind] += units;
}

template <class Ground> bool ground_route<Ground>::waits() noexcept {
    if constexpr (!Ground::whole_map) {
        if (ground_.limited()) {
            finish(route_state::block_limit);
            return true;
        }
        if (const auto missing = ground_.lacking()) {
            result_.missing = *missing;
            result_.used_closed = reads_.used_closed();
            state_ = route_state::missing_block;
            return true;
        }
    }
    return false;
}

template <class Ground>
template <class Request>
bool ground_route<Ground>::take(Request& request, uint64_t limit, uint64_t& spent) {
    const auto next = request.next();
    const auto weight = work_weight(next);
    const auto count = affordable(weight, limit, spent);
    if (count == 0)
        return false;
    pay({weight, endpoint_work + static_cast<std::size_t>(next)}, request.step(count), spent);
    return !waits();
}

template <class Ground>
bool ground_route<Ground>::admit(endpoint_request<Ground>& endpoint, uint64_t limit, uint64_t& spent) {
    if (endpoint.next() != operation::done)
        return take(endpoint, limit, spent);
    const bool closed = [&] {
        if constexpr (Ground::whole_map)
            return false;
        else
            return !endpoint.result() && stage_ == stage::admit_goal &&
                   ground_.closed_goal(question_.search.goal).has_value();
    }();
    if (waits())
        return false;
    if (stage_ == stage::admit_goal) {
        if (endpoint.result() || closed)
            begin_search(ground_.selected(), closed);
        else
            finish(route_state::finished);
    } else if (endpoint.result()) {
        leave_start();
    } else {
        back_.emplace(ground_, question_.search.start);
        stage_ = stage::go_back;
    }
    return true;
}

template <class Ground>
bool ground_route<Ground>::go_back(way_back_request<Ground>& back, uint64_t limit, uint64_t& spent) {
    if (back.next() != operation::done)
        return take(back, limit, spent);
    if (const auto place = back.place()) {
        place_ = ground_.feet(*place);
        leave_start();
    } else {
        finish(route_state::finished);
    }
    return true;
}

template <class Ground> void ground_route<Ground>::leave_start() {
    if (question_.search.goal.kind == goal_kind::point) {
        endpoint_.emplace(ground_, question_.search.goal.anchor);
        stage_ = stage::admit_goal;
    } else {
        begin_search(ground_.selected());
    }
}

template <class Ground> void ground_route<Ground>::begin_search(const selection& selected, bool goal_closed) {
    endpoint_.reset();
    auto request = question_.search;
    request.goal_closed = goal_closed;
    if (place_) {
        request.start = *place_;
        request.keeps_start = true;
    }
    search_.emplace(workspace_).begin(selected, request);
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
    if constexpr (!Ground::whole_map) {
        if (found.state == search_state::missing_block) {
            result_.missing = found.missing;
            result_.used_closed = found.used_closed;
            state_ = route_state::missing_block;
            return false;
        }
        if (found.state == search_state::block_limit) {
            finish(route_state::block_limit);
            return true;
        }
    }
    if (found.state != search_state::ready) {
        const bool cells = question_.search.goal.kind == goal_kind::cells;
        finish(cells ? route_state::invalid_cells : route_state::invalid_goal);
        return true;
    }
    result_ = {found.status, found.price, found.expanded, found.raw_count, found.certified,
               found.pulled, {},          found.route};
    result_.goes_back = place_.has_value();
    if (!question_.straighten || found.status == search_status::unreachable) {
        answer();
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
        answer();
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
    held_world_ = {};
    map_.begin(selected, question);
}

void route_query::begin(const world_view& selected, const route_question& question, route_entry entry) {
    if (!world_)
        world_ = std::make_unique<ground_route<world_ground>>();
    map_.abandon();
    in_world_ = true;
    entry_ = entry;
    held_world_ = selected;
    change_reported_ = false;
    world_->begin(selected, question);
}

bool route_query::matches(const world_view& selected, const route_question& question) const noexcept {
    return in_world_ && world_->state() != route_state::idle && held_world_.stream == selected.stream &&
           held_world_.body == selected.body && held_world_.areas == selected.areas && world_->matches(question);
}

void route_query::take_list(const world_view& selected, bool close_missing) {
    if (held_world_.pin && held_world_.pin->changed())
        evict_world(*held_world_.pin);
    if (world_->state() == route_state::changed && !change_reported_)
        return;
    change_reported_ = false;
    world_->take_list(selected, close_missing);
    if (world_->state() != route_state::changed)
        held_world_ = selected;
    else
        drop_list();
}

void route_query::unclaim() noexcept {
    while (const auto pin = held_world_.pin) {
        // The loader marks the pin before it claims the query, so one side sees the other's store.
        claimed_.clear(std::memory_order_seq_cst);
        if (!pin->changed() || !claim())
            return;
        evict_world(*pin);
    }
    claimed_.clear(std::memory_order_release);
}

void route_query::try_evict_world(const world_hold& held) noexcept {
    if (!claimed_.test_and_set(std::memory_order_seq_cst)) {
        evict_world(held);
        unclaim();
    }
}

void route_query::evict_world(const world_hold& held) noexcept {
    if (held_world_.pin.get() == &held) {
        world_->invalidate();
        change_reported_ = false;
        drop_list();
    }
}

void route_query::drop_list() noexcept {
    held_world_.owner.reset();
    held_world_.pin.reset();
}

uint64_t route_query::run(uint64_t quota) {
    if (!in_world_)
        return map_.run(quota, meter_);
    if (held_world_.pin && held_world_.pin->changed())
        evict_world(*held_world_.pin);
    const auto spent = world_->run(quota, meter_);
    if (held_world_.pin && held_world_.pin->changed())
        evict_world(*held_world_.pin);
    else if (world_->state() == route_state::changed)
        drop_list();
    return spent;
}

void route_query::abandon() noexcept {
    map_.abandon();
    if (world_)
        world_->abandon();
    held_world_ = {};
}

route_state route_query::state() const noexcept { return in_world_ ? world_->state() : map_.state(); }

const route_result& route_query::result() const noexcept { return in_world_ ? world_->result() : map_.result(); }

std::size_t route_query::storage_bytes() const noexcept {
    return sizeof(*this) + map_.storage_bytes() + (world_ ? sizeof(*world_) + world_->storage_bytes() : 0);
}

} // namespace khaoz::worlddata::nav
