#include "search.hpp"
#include "footprint_geometry.hpp"
#include "search_topology.hpp"

#include <algorithm>
#include <cmath>
#include <cstdlib>
#include <limits>
#include <utility>

namespace khaoz::worlddata::nav {
namespace {

constexpr auto phases = static_cast<std::size_t>(search_phase::done);
constexpr std::array<unsigned, phases> weights{2, 2, 2, 4, 1, 1, 0, 4, 4, 1, 6, 3, 1, 1, 2, 2, 1, 2, 1, 3, 2};
// These phases take many operations of one weight in one step.
constexpr auto repeats = [] {
    std::array<bool, phases> result{};
    for (const auto phase :
         {search_phase::snap, search_phase::certificate_progress, search_phase::search_progress, search_phase::neighbor,
          search_phase::sight, search_phase::pull_run, search_phase::pull_cell})
        result[static_cast<std::size_t>(phase)] = true;
    return result;
}();
constexpr uint8_t every_exit = 0xff;
constexpr unsigned orthogonals = 4;
// The exits that the open orthogonal neighbours leave: a diagonal needs both of its companions.
constexpr auto corners = [] {
    std::array<uint8_t, std::size_t{1} << orthogonals> result{};
    for (unsigned open = 0; open < result.size(); ++open) {
        unsigned exits = (1u << orthogonals) - 1;
        for (unsigned i = orthogonals; i < directions.size(); ++i) {
            const unsigned x = directions[i].x > 0 ? 0 : 1;
            const unsigned z = directions[i].z > 0 ? 2 : 3;
            if ((open >> x & 1u) != 0 && (open >> z & 1u) != 0)
                exits |= 1u << i;
        }
        result[open] = static_cast<uint8_t>(exits);
    }
    return result;
}();

double distance_squared(khaoz_nav_vector a, khaoz_nav_vector b) noexcept {
    const double dx = static_cast<double>(a.x) - b.x;
    const double dy = static_cast<double>(a.y) - b.y;
    const double dz = static_cast<double>(a.z) - b.z;
    return dx * dx + dy * dy + dz * dz;
}

// NaN when either side is NaN, which std::min leaves to the order of its arguments.
double min_or_nan(double a, double b) noexcept { return std::isnan(a) || std::isnan(b) ? a + b : std::min(a, b); }

} // namespace

uint64_t ground_search::run(uint64_t quota, search_work* work, uint64_t spent_before) {
    const auto limit = quota == 0 ? std::numeric_limits<uint64_t>::max() : quota;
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
            probe_layer();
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
        case search_phase::sight:
            operations = sight(most);
            break;
        case search_phase::pull_run:
        case search_phase::pull_line:
        case search_phase::pull_cell:
            operations = pull(most);
            break;
        default:
            std::abort();
        }
        const auto units = weight * operations;
        spent += units;
        if (work && index < counted_phases)
            (*work)[index] += units;
    }
    return spent - spent_before;
}

search_result ground_search::result() const noexcept {
    auto result = answer_;
    if (result.state == search_state::ready)
        result.route = workspace_.route_;
    return result;
}

void ground_search::finish(search_status status) noexcept {
    answer_.state = search_state::ready;
    answer_.status = status;
    workspace_.release_blocks();
    rings_.reset();
    line_.reset();
    view_ = {};
    phase_ = search_phase::done;
}

void ground_search::refuse(search_state reason) noexcept {
    finish();
    answer_.state = reason;
}

void ground_search::begin_certificate() {
    const auto& topology = *view_.owner->topology;
    label_ = topology.component(grid(start_), start_);
    if (label_ != no_component) {
        component_ = topology.members(label_);
        if (!component_.empty() && workspace_.members_.size() <= certificate_comparison_limit / component_.size()) {
            component_index_ = 0;
            progress_index_ = 0;
            phase_ = search_phase::certificate_label;
            return;
        }
    }
    phase_ = search_phase::seed;
}

void ground_search::certificate_label() {
    const auto cell = workspace_.members_[progress_index_++].cell;
    const auto label = view_.owner->topology->component(grid(cell), cell);
    if (label == no_component || label == label_)
        phase_ = search_phase::seed;
    else if (progress_index_ == workspace_.members_.size())
        begin_progress(start_, progress_use::certificate_start);
}

void ground_search::begin_progress(node cell, progress_use use) {
    progress_use_ = use;
    progress_feet_ = feet(cell);
    nan_progress_ = nan_members_ || (!baked_ && !finite(progress_feet_));
    progress_ = std::numeric_limits<double>::infinity();
    progress_index_ = 0;
    phase_ = use == progress_use::certificate_start || use == progress_use::certificate_node
                 ? search_phase::certificate_progress
                 : search_phase::search_progress;
}

uint64_t ground_search::compare_progress(uint64_t most) {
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

void ground_search::certificate_progress() {
    if (!std::isfinite(progress_) || progress_ < start_progress_) {
        phase_ = search_phase::seed;
        return;
    }
    if (component_index_ < component_.size() && component_[component_index_] == start_)
        ++component_index_;
    if (component_index_ == component_.size()) {
        answer_.certified = true;
        finish();
        return;
    }
    begin_progress(component_[component_index_++], progress_use::certificate_node);
}

void ground_search::seed() {
    // A start that rounded out of its grid is measured where it is and searched from the cell that its index names.
    const auto measured = start_;
    if (!grid(start_).contains(start_.x, start_.z)) {
        const auto named = indexed_cell(start_);
        if (!named) {
            finish();
            return;
        }
        start_ = *named;
    }
    closest_ = workspace_.locate(view_, start_);
    auto& block = workspace_.blocks_[closest_.block];
    block.prices[closest_.offset] = 0.0;
    block.parents[closest_.offset] = no_parent;
    block.edges[closest_.offset] = incoming_edge::walk;
    block.states[closest_.offset] = search_workspace::cell_phase::open;
    workspace_.push(closest_, priority(start_));
    begin_progress(measured, progress_use::search_start);
}

void ground_search::next_pop() {
    if (!workspace_.queue_.empty() && answer_.expanded < request_.cell_limit)
        phase_ = search_phase::pop;
    else
        begin_route();
}

void ground_search::pop() {
    current_ = workspace_.pop();
    auto& block = workspace_.blocks_[current_.block];
    auto& state = block.states[current_.offset];
    if (state == search_workspace::cell_phase::closed) {
        next_pop();
        return;
    }
    state = search_workspace::cell_phase::closed;
    current_parent_ = answer_.expanded;
    ++answer_.expanded;
    workspace_.expanded_.push_back(current_);
    current_node_ = workspace_.position(current_);
    begin_progress(current_node_, progress_use::popped_node);
}

void ground_search::finish_pop() {
    if (progress_ < closest_progress_) {
        closest_progress_ = progress_;
        closest_ = current_;
    }
    if (is_goal(current_node_)) {
        reached_ = true;
        closest_ = current_;
        begin_route();
        return;
    }
    const auto& block = workspace_.blocks_[current_.block];
    const auto offset = page::offset(current_node_.x, current_node_.z);
    current_price_ = block.prices[current_.offset];
    exits_ = block.map_page ? block.map_page->cells[offset].exits : 0;
    if (view_.areas != 0)
        exits_ &= static_cast<uint8_t>(~block.refusals.at(offset).exits);
    // A start can round into a blocked cell, and a plain search leaves it in every direction.
    else if (plain_ && !(block.map_page && block.map_page->cells[offset].accepted))
        exits_ = every_exit;
    if (exits_ != 0)
        exits_ = open_exits(exits_);
    walking_ = view_.owner->bound->walking(current_node_.layer);
    direction_ = 0;
    phase_ = search_phase::neighbor;
}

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

uint8_t ground_search::open_exits(unsigned exits) const noexcept {
    const auto open = [&](unsigned i) {
        return allowed({current_node_.layer, current_node_.x + directions[i].x, current_node_.z + directions[i].z});
    };
    unsigned around = 0;
    for (unsigned i = 0; i < orthogonals; ++i)
        around |= static_cast<unsigned>(open(i)) << i;
    exits &= corners[around];
    // An admitted exit already certifies the target on the base map for the baked body.
    if (judges_targets_)
        for (unsigned i = 0; i < directions.size(); ++i)
            if ((exits >> i & 1u) != 0 && !(i < orthogonals ? (around >> i & 1u) != 0 : open(i)))
                exits &= ~(1u << i);
    return static_cast<uint8_t>(exits);
}

uint64_t ground_search::neighbors(uint64_t most) {
    const auto operations = std::min<uint64_t>(directions.size() - direction_, most);
    const auto end = direction_ + static_cast<unsigned>(operations);
    const auto [layer, x, z] = current_node_;
    for (; direction_ < end; ++direction_)
        if ((exits_ & (1u << direction_)) != 0)
            relax({layer, x + directions[direction_].x, z + directions[direction_].z},
                  current_price_ + (direction_ < orthogonals ? walking_.orthogonal : walking_.diagonal),
                  incoming_edge::walk);
    if (direction_ < directions.size())
        return operations;
    const auto* page = workspace_.blocks_[current_.block].map_page;
    links_ = page ? page->links_at(page::offset(x, z)) : std::span<const khaoz_nav_link>{};
    if (links_.empty())
        next_pop();
    else {
        phase_ = search_phase::link;
        link_index_ = 0;
    }
    return operations;
}

void ground_search::link() {
    const auto& source = workspace_.blocks_[current_.block];
    const auto& link = links_[link_index_++];
    const node target{link.to_layer, link.to_x, link.to_z};
    if ((!request_.walk_only || link.kind == KHAOZ_NAV_LINK_STAIR) && allowed(target) &&
        (view_.areas == 0 ||
         !source.refusals.refuses_link(static_cast<std::size_t>(&link - source.map_page->links.data()))))
        relax(target, current_price_ + link.cost, static_cast<incoming_edge>(link.kind + 1));
    if (link_index_ == links_.size())
        next_pop();
}

void ground_search::relax(node target, double price, incoming_edge edge) {
    if (!std::isfinite(price))
        return;
    const auto cell = workspace_.locate(view_, target, current_.block);
    auto& block = workspace_.blocks_[cell.block];
    const auto i = cell.offset;
    const auto state = block.states[i];
    if (state == search_workspace::cell_phase::closed ||
        (state == search_workspace::cell_phase::open && !(price < block.prices[i])))
        return;
    block.prices[i] = price;
    block.parents[i] = current_parent_;
    block.edges[i] = edge;
    block.states[i] = search_workspace::cell_phase::open;
    workspace_.push(cell, price + priority(target));
}

void ground_search::begin_route() {
    if (!reached_ && workspace_.position(closest_) == start_) {
        finish();
        return;
    }
    route_cell_ = closest_;
    answer_.price = workspace_.blocks_[closest_.block].prices[closest_.offset];
    waypoint_ = 0;
    phase_ = search_phase::parent;
}

void ground_search::route_parent() {
    workspace_.chain_.push_back(route_cell_);
    const auto parent = workspace_.blocks_[route_cell_.block].parents[route_cell_.offset];
    if (parent != no_parent)
        route_cell_ = workspace_.expanded_[parent];
    else if (workspace_.chain_.size() > 1)
        phase_ = search_phase::reverse;
    else
        begin_decode();
}

void ground_search::reverse() {
    auto& chain = workspace_.chain_;
    std::swap(chain[waypoint_], chain[chain.size() - 1 - waypoint_]);
    if (++waypoint_ == chain.size() / 2)
        begin_decode();
}

void ground_search::begin_decode() {
    const auto& chain = workspace_.chain_;
    waypoint_ = 0;
    if (chain.size() > 1) {
        const auto first_edge = chain[1];
        if (workspace_.blocks_[first_edge.block].edges[first_edge.offset] == incoming_edge::walk)
            waypoint_ = 1;
    }
    answer_.raw_count = static_cast<uint32_t>(chain.size() - waypoint_);
    // The pull needs the start cell, which is where its first line begins.
    if (pulls())
        waypoint_ = 0;
    phase_ = search_phase::decode;
}

void ground_search::decode() {
    const auto cell = workspace_.chain_[waypoint_++];
    const auto position = workspace_.position(cell);
    const auto center = feet(position);
    workspace_.decoded_.push_back({position, center.x, center.z, workspace_.blocks_[cell.block].edges[cell.offset]});
    if (waypoint_ != workspace_.chain_.size())
        return;
    if (pulls())
        begin_pull();
    else
        phase_ = search_phase::allocate;
}

void ground_search::allocate() {
    workspace_.route_.resize(workspace_.decoded_.size());
    waypoint_ = 0;
    phase_ = search_phase::copy;
}

void ground_search::copy() {
    workspace_.route_[waypoint_] = workspace_.decoded_[waypoint_];
    if (++waypoint_ == workspace_.route_.size())
        finish(reached_ ? search_status::complete : search_status::partial);
}

} // namespace khaoz::worlddata::nav
