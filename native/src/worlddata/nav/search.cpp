#include "search.hpp"
#include "search_plain.hpp"
#include "search_prepare.hpp"

#include <algorithm>
#include <cmath>
#include <limits>
#include <utility>

namespace khaoz::worlddata::nav {
namespace {

constexpr auto phases = static_cast<std::size_t>(search_phase::done);
constexpr std::array<unsigned, phases> weights{2, 2, 2, 4, 1, 1, 0, 4, 4, 1, 6, 3, 1, 1, 2, 2, 1, 2, 1, 3, 2, 1};
// These phases take many operations of one weight in one step.
constexpr auto repeats = [] {
    std::array<bool, phases> result{};
    for (const auto phase :
         {search_phase::snap, search_phase::certificate_progress, search_phase::search_progress, search_phase::neighbor,
          search_phase::sight, search_phase::pull_run, search_phase::pull_cell, search_phase::area})
        result[static_cast<std::size_t>(phase)] = true;
    return result;
}();
constexpr unsigned weight_of(search_phase phase) noexcept { return weights[static_cast<std::size_t>(phase)]; }

// What a search spends on a cell and a walk does not. Both compare the cell with the goal.
constexpr uint64_t search_weight = weight_of(search_phase::pop) + directions.size() * weight_of(search_phase::neighbor);

double distance_squared(khaoz_nav_vector a, khaoz_nav_vector b) noexcept {
    const double dx = static_cast<double>(a.x) - b.x;
    const double dy = static_cast<double>(a.y) - b.y;
    const double dz = static_cast<double>(a.z) - b.z;
    return dx * dx + dy * dy + dz * dz;
}

// NaN when either side is NaN, which std::min leaves to the order of its arguments.
double min_or_nan(double a, double b) noexcept { return std::isnan(a) || std::isnan(b) ? a + b : std::min(a, b); }

} // namespace

template <class Ground> uint64_t basic_search<Ground>::run(uint64_t quota, search_work* work, uint64_t spent_before) {
    const auto limit = quota == 0 ? std::numeric_limits<uint64_t>::max() : quota;
    if constexpr (!Ground::whole_map)
        if (answer_.state == search_state::missing_block)
            return 0;
    uint64_t spent = spent_before;
    while (phase_ != search_phase::done) {
        const auto index = static_cast<std::size_t>(phase_);
        const auto weight = weights[index];
        if (spent != 0 && (spent >= limit || weight > limit - spent))
            break;
        const auto most = repeats[index] ? std::max<uint64_t>(1, (limit - spent) / weight) : 1;
        uint64_t operations = 1;
        switch (phase_) {
        case search_phase::layer:
            probe_level();
            break;
        case search_phase::snap:
            operations = snap(most);
            break;
        case search_phase::member_box:
            member_box();
            break;
        case search_phase::member:
            member();
            break;
        case search_phase::certificate_label:
            certificate_label();
            break;
        case search_phase::certificate_progress:
        case search_phase::search_progress:
            operations = compare_progress(most);
            break;
        case search_phase::seed:
            seed();
            break;
        case search_phase::pop:
            pop();
            break;
        case search_phase::neighbor:
            operations = neighbors(most);
            break;
        case search_phase::link:
            link();
            break;
        case search_phase::parent:
            route_parent();
            break;
        case search_phase::reverse:
            reverse();
            break;
        case search_phase::decode:
            decode();
            break;
        case search_phase::allocate:
            allocate();
            break;
        case search_phase::copy:
            copy();
            break;
        default:
            if constexpr (Ground::whole_map)
                operations = phase_ == search_phase::sight ? sight(most) : pull(most);
            else
                operations = walk_area(most);
        }
        const auto units = weight * operations;
        spent += units;
        if (work && index < counted_phases)
            (*work)[index] += units;
        if constexpr (!Ground::whole_map) {
            if (!waits())
                continue;
            if (ground_.limited()) {
                refuse(search_state::block_limit);
            } else {
                answer_.state = search_state::missing_block;
                answer_.missing = ground_.lacking().value_or(block_place{});
            }
            break;
        }
    }
    return spent - spent_before;
}

template <class Ground> search_result basic_search<Ground>::result() const noexcept {
    auto result = answer_;
    if (result.state == search_state::ready)
        result.route = workspace_.route_;
    if constexpr (!Ground::whole_map)
        if (ground_.selected().reads)
            result.used_closed = ground_.selected().reads->used_closed();
    return result;
}

template <class Ground> void basic_search<Ground>::finish(search_status status) noexcept {
    answer_.state = search_state::ready;
    answer_.status = status;
    workspace_.release_patches();
    if constexpr (Ground::whole_map) {
        plain_.release();
    } else {
        if (ground_.selected().reads)
            answer_.used_closed = ground_.selected().reads->used_closed();
        walk_.release();
        stand_ = {};
        links_ = {};
    }
    ground_ = {};
    phase_ = search_phase::done;
}

template <class Ground> void basic_search<Ground>::refuse(search_state reason) noexcept {
    finish();
    answer_.state = reason;
}

template <class Ground>
bool basic_search<Ground>::take_list(const selection& selected)
    requires(!Ground::whole_map)
{
    const auto& old = ground_.selected();
    if (!old.owner || &old.owner->identity() != &selected.owner->identity() || old.body != selected.body ||
        old.areas != selected.areas || (old.owner != selected.owner && !old.reads->compatible(*selected.owner))) {
        refuse(search_state::changed);
        return false;
    }
    if (old.owner != selected.owner)
        old.reads->take_list(*selected.owner);
    rebind_list({selected.owner, selected.body, selected.areas, old.reads});
    return true;
}

template <class Ground>
void basic_search<Ground>::rebind_list(const selection& selected) noexcept
    requires(!Ground::whole_map)
{
    if (ground_.selected().owner != selected.owner) {
        ground_.take_list(selected);
        for (uint32_t i = 0; i < workspace_.used_patches_; ++i) {
            auto& patch = workspace_.patches_[i];
            patch.footing = ground_.footing_at(patch.origin);
        }
        const bool using_stand =
            phase_ == search_phase::neighbor || phase_ == search_phase::link ||
            (phase_ == search_phase::search_progress && progress_use_ == progress_use::popped_node);
        stand_ = using_stand ? ground_.open(workspace_.patches_[current_.patch].footing, current_node_)
                             : typename Ground::stand{};
        links_ = phase_ == search_phase::link ? ground_.links(stand_) : std::span<const typename Ground::link_row>{};
        if (phase_ == search_phase::certificate_label || phase_ == search_phase::certificate_progress ||
            phase_ == search_phase::area)
            walk_.take_list(ground_.world());
        else
            walk_.release();
    }
    ground_.ask_again();
    answer_.state = search_state::work_limit;
    answer_.missing = {};
}

template <class Ground> void basic_search<Ground>::begin_certificate() {
    phase_ = search_phase::seed;
    if constexpr (Ground::whole_map) {
        area_ = ground_.area_of(start_);
        if (area_ == no_component)
            return;
        const auto cells = ground_.small_area(area_);
        if (cells == 0 || workspace_.members_.size() > certificate_comparison_limit / cells)
            return;
        walk_ = ground_.walk(area_);
    } else {
        if (workspace_.members_.front().cell.layer < 0)
            return;
        const auto start = ground_.area_of(start_);
        const auto goal = ground_.area_of(workspace_.members_.front().cell);
        if (start == goal)
            return;
        walk_.begin(ground_.selected(), {.start = start, .goal = goal});
        const auto cells = walk_.cells();
        if (cells == 0 || workspace_.members_.size() > certificate_comparison_limit / cells)
            return;
        const auto searched = std::min<uint64_t>(cells, request_.cell_limit);
        const auto comparisons = workspace_.members_.size() * weight_of(search_phase::search_progress);
        const auto labels = workspace_.members_.size() * weight_of(search_phase::certificate_label);
        const auto columns = walk_.parts().size() * block_columns * weight_of(search_phase::area);
        if (columns + cells * comparisons + labels >= searched * (search_weight + comparisons) ||
            !ground_.observe(walk_.parts()))
            return;
    }
    progress_index_ = 0;
    phase_ = search_phase::certificate_label;
}

template <class Ground> void basic_search<Ground>::certificate_label() {
    const auto area = ground_.area_of(workspace_.members_[progress_index_++].cell);
    const bool may_reach = [&] {
        if constexpr (Ground::whole_map)
            return area == no_component || area == area_;
        else
            return area.label == not_loaded || walk_.contains(area);
    }();
    if (may_reach)
        phase_ = search_phase::seed;
    else if (progress_index_ == workspace_.members_.size())
        begin_progress(ground_.feet(start_), progress_use::certificate_start);
}

template <class Ground> void basic_search<Ground>::begin_progress(khaoz_nav_vector feet, progress_use use) {
    progress_use_ = use;
    progress_feet_ = feet;
    nan_progress_ = nan_members_ || !ground_.measurable(feet);
    progress_ = std::numeric_limits<double>::infinity();
    progress_index_ = 0;
    phase_ = use == progress_use::certificate_start || use == progress_use::certificate_node
                 ? search_phase::certificate_progress
                 : search_phase::search_progress;
}

template <class Ground> uint64_t basic_search<Ground>::compare_progress(uint64_t most) {
    const auto& members = workspace_.members_;
    const auto operations = std::min<uint64_t>(members.size() - progress_index_, most);
    const auto end = progress_index_ + static_cast<std::size_t>(operations);
    if (nan_progress_)
        for (auto i = progress_index_; i < end; ++i)
            progress_ = min_or_nan(progress_, distance_squared(progress_feet_, members[i].feet));
    else
        for (auto i = progress_index_; i < end; ++i)
            progress_ = std::min(progress_, distance_squared(progress_feet_, members[i].feet));
    progress_index_ = end;
    if (end != members.size())
        return operations;
    switch (progress_use_) {
    case progress_use::certificate_start:
        start_progress_ = progress_;
        certificate_progress();
        break;
    case progress_use::certificate_node:
        certificate_progress();
        break;
    case progress_use::search_start:
        closest_progress_ = progress_;
        next_pop();
        break;
    case progress_use::popped_node:
        finish_pop();
        break;
    }
    return operations;
}

template <class Ground> void basic_search<Ground>::certificate_progress() {
    if (!std::isfinite(progress_) || progress_ < start_progress_)
        phase_ = search_phase::seed;
    else if constexpr (Ground::whole_map)
        walk_area(1);
    else
        phase_ = search_phase::area;
}

template <class Ground> uint64_t basic_search<Ground>::walk_area(uint64_t most) {
    uint64_t columns = 0;
    std::optional<node> cell;
    do
        cell = walk_.next(most - columns, columns);
    while (cell && *cell == start_);
    if (cell) {
        begin_progress(ground_.feet(*cell), progress_use::certificate_node);
    } else if (walk_.over()) {
        answer_.certified = true;
        finish();
    }
    return std::max<uint64_t>(1, columns);
}

template <class Ground> void basic_search<Ground>::seed() {
    // A start that rounded out of its grid is measured where it is and searched from the cell that its index names.
    const auto measured = ground_.feet(start_);
    const auto cell = ground_.searched_cell(start_);
    if (!cell) {
        finish();
        return;
    }
    start_ = *cell;
    closest_ = workspace_.locate(ground_, start_);
    auto& patch = workspace_.patches_[closest_.patch];
    patch.prices[closest_.offset] = 0.0;
    patch.parents[closest_.offset] = no_parent;
    patch.edges[closest_.offset] = incoming_edge::walk;
    patch.states[closest_.offset] = cell_phase::open;
    workspace_.push(closest_, priority(start_));
    begin_progress(measured, progress_use::search_start);
}

template <class Ground> void basic_search<Ground>::next_pop() {
    if (!workspace_.queue_.empty() && answer_.expanded < request_.cell_limit)
        phase_ = search_phase::pop;
    else
        begin_route();
}

template <class Ground> void basic_search<Ground>::pop() {
    const auto next = workspace_.queue_.front().cell;
    auto& patch = workspace_.patches_[next.patch];
    auto& state = patch.states[next.offset];
    if (state == cell_phase::closed) {
        workspace_.pop();
        next_pop();
        return;
    }
    const auto cell = workspace_.position(next);
    stand_ = ground_.open(patch.footing, cell);
    if (waits())
        return;
    workspace_.pop();
    state = cell_phase::closed;
    if constexpr (!Ground::whole_map)
        if (!stand_.body) {
            next_pop();
            return;
        }
    current_ = next;
    current_parent_ = answer_.expanded;
    ++answer_.expanded;
    workspace_.expanded_.push_back(current_);
    current_node_ = cell;
    begin_progress(ground_.feet(stand_, current_node_), progress_use::popped_node);
}

template <class Ground> void basic_search<Ground>::finish_pop() {
    if (is_goal(current_node_)) {
        reached_ = true;
        closest_ = current_;
        begin_route();
        return;
    }
    exits_ = ground_.exits(stand_, current_node_);
    if constexpr (!Ground::whole_map)
        // A link begins on the centre of the cell, but a first step where the body stands.
        if (current_parent_ == 0 && stand_.leans)
            exits_ = ground_.first_steps(current_node_, request_.start, exits_);
    if (waits())
        return;
    if (progress_ < closest_progress_) {
        closest_progress_ = progress_;
        closest_ = current_;
    }
    current_price_ = workspace_.patches_[current_.patch].prices[current_.offset];
    walking_ = ground_.walking(current_node_);
    direction_ = 0;
    phase_ = search_phase::neighbor;
}

template <class Ground> uint64_t basic_search<Ground>::neighbors(uint64_t most) {
    const auto operations = std::min<uint64_t>(directions.size() - direction_, most);
    const auto end = direction_ + static_cast<unsigned>(operations);
    for (; direction_ < end; ++direction_)
        if ((exits_ & (1u << direction_)) != 0)
            relax(ground_.neighbour(stand_, current_node_, direction_),
                  current_price_ + (direction_ < orthogonals ? walking_.orthogonal : walking_.diagonal),
                  incoming_edge::walk);
    if (direction_ < directions.size())
        return operations;
    links_ = ground_.links(stand_);
    if (links_.empty())
        next_pop();
    else {
        phase_ = search_phase::link;
        link_index_ = 0;
    }
    return operations;
}

template <class Ground> void basic_search<Ground>::link() {
    const auto& link = links_[link_index_];
    const bool enters =
        (!request_.walk_only || link.kind == KHAOZ_NAV_LINK_STAIR) && ground_.enters(stand_, current_node_, link);
    if (waits())
        return;
    if (enters)
        relax(ground_.target(current_node_, link), current_price_ + ground_.price(link),
              static_cast<incoming_edge>(link.kind + 1));
    if (++link_index_ == links_.size())
        next_pop();
}

template <class Ground> void basic_search<Ground>::relax(node target, double price, incoming_edge edge) {
    if (!std::isfinite(price))
        return;
    const auto cell = workspace_.locate(ground_, target, current_.patch);
    const auto& patch = workspace_.patches_[cell.patch];
    const auto state = patch.states[cell.offset];
    if (state == cell_phase::unseen || (state == cell_phase::open && price < patch.prices[cell.offset]))
        improve(target, cell, price, edge);
}

template <class Ground>
void basic_search<Ground>::improve(node target, address cell, double price, incoming_edge edge) {
    auto& patch = workspace_.patches_[cell.patch];
    const auto i = cell.offset;
    patch.prices[i] = price;
    patch.parents[i] = current_parent_;
    patch.edges[i] = edge;
    patch.states[i] = cell_phase::open;
    workspace_.push(cell, price + priority(target));
}

template <class Ground> bool basic_search<Ground>::is_goal(node cell) const noexcept {
    const auto& members = workspace_.members_;
    if (members.size() == 1)
        return members.front().cell == cell;
    const auto at = std::ranges::lower_bound(members, cell, Ground::before, &search_member::cell);
    return at != members.end() && at->cell == cell;
}

template <class Ground> double basic_search<Ground>::priority(node cell) const noexcept {
    if constexpr (Ground::whole_map)
        if (!ground_.shared_frame())
            return ground_.world_bound(cell, request_.goal, workspace_.members_.front().feet);
    return ground_.steps_bound(cell, {cell.layer, std::clamp(cell.x, member_bounds_.x0, member_bounds_.x1),
                                      std::clamp(cell.z, member_bounds_.z0, member_bounds_.z1)});
}

template <class Ground> void basic_search<Ground>::begin_route() {
    if (!reached_ && workspace_.position(closest_) == start_) {
        finish();
        return;
    }
    route_cell_ = closest_;
    answer_.price = workspace_.patches_[closest_.patch].prices[closest_.offset];
    waypoint_ = 0;
    phase_ = search_phase::parent;
}

template <class Ground> void basic_search<Ground>::route_parent() {
    workspace_.chain_.push_back(route_cell_);
    const auto parent = workspace_.patches_[route_cell_.patch].parents[route_cell_.offset];
    if (parent != no_parent)
        route_cell_ = workspace_.expanded_[parent];
    else if (workspace_.chain_.size() > 1)
        phase_ = search_phase::reverse;
    else
        begin_decode();
}

template <class Ground> void basic_search<Ground>::reverse() {
    auto& chain = workspace_.chain_;
    std::swap(chain[waypoint_], chain[chain.size() - 1 - waypoint_]);
    if (++waypoint_ == chain.size() / 2)
        begin_decode();
}

template <class Ground> void basic_search<Ground>::begin_decode() {
    const auto& chain = workspace_.chain_;
    waypoint_ = 0;
    if (chain.size() > 1) {
        const auto first_edge = chain[1];
        if (workspace_.patches_[first_edge.patch].edges[first_edge.offset] == incoming_edge::walk)
            waypoint_ = 1;
    }
    answer_.raw_count = static_cast<uint32_t>(chain.size() - waypoint_);
    // The pull needs the start cell, which is where its first line begins.
    if (pulls())
        waypoint_ = 0;
    phase_ = search_phase::decode;
}

template <class Ground> void basic_search<Ground>::decode() {
    const auto& chain = workspace_.chain_;
    const auto cell = chain[waypoint_];
    const auto position = workspace_.position(cell);
    const auto center = ground_.feet(position);
    const auto edge = workspace_.patches_[cell.patch].edges[cell.offset];
    const bool new_level = edge == incoming_edge::stair
                               ? ground_.apart(workspace_.position(chain[waypoint_ - 1]), position)
                               : edge != incoming_edge::walk;
    workspace_.decoded_.push_back({position, center.x, center.z, edge, new_level});
    if (++waypoint_ != chain.size())
        return;
    phase_ = search_phase::allocate;
    if constexpr (Ground::whole_map)
        if (pulls())
            begin_pull();
}

template <class Ground> void basic_search<Ground>::allocate() {
    workspace_.route_.resize(workspace_.decoded_.size());
    waypoint_ = 0;
    phase_ = search_phase::copy;
}

template <class Ground> void basic_search<Ground>::copy() {
    workspace_.route_[waypoint_] = workspace_.decoded_[waypoint_];
    if (++waypoint_ == workspace_.route_.size())
        finish(reached_ ? search_status::complete : search_status::partial);
}

template class basic_workspace<map_ground>;
template class basic_search<map_ground>;
template class basic_workspace<world_ground>;
template class basic_search<world_ground>;

} // namespace khaoz::worlddata::nav
