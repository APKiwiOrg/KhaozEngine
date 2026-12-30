#include "nav_world_judge.hpp"
#include "worlddata/nav/exclusions.hpp"

#include <algorithm>
#include <bit>
#include <cmath>
#include <limits>

namespace nav_test {

nav::world_identity identity_of(const cut_pieces& pieces) {
    REQUIRE(!pieces.squares.empty());
    const auto& facts = pieces.squares.begin()->second;
    nav::world_identity identity{facts.frame, facts.rules, facts.bodies, {}};
    for (const auto& [place, square] : pieces.squares)
        identity.squares.push_back(place);
    return identity;
}

std::shared_ptr<const nav::path_world> load(const cut_pieces& pieces) {
    std::vector<std::shared_ptr<const nav::block>> blocks;
    blocks.reserve(pieces.blocks.size());
    for (const auto& [place, block] : pieces.blocks)
        blocks.push_back(block);
    return nav::path_world::create(identity_of(pieces))->with(blocks);
}

world_judge::world_judge(whole_map map, std::shared_ptr<const nav::path_world> world, uint32_t body)
    : map_(std::move(map)), world_(std::move(world)), body_(body) {}

nav::node world_judge::in_world(nav::node cell) const {
    const auto own = map().cell(cell);
    int32_t rank = own.accepted ? 0 : -1;
    for (const auto& grid : map().layers)
        if (const auto other = grid.cell(cell.x, cell.z); other.accepted && other.surface < own.surface)
            ++rank;
    return {rank, cell.x + map_.first.x, cell.z + map_.first.z};
}

void world_judge::ask(const nav::search_request& request, uint32_t areas, uint64_t quota) {
    const auto run = [&](auto& search, const auto& view, const nav::search_request& question, uint64_t slice) {
        search.begin(view, question);
        while (search.result().state == nav::search_state::work_limit)
            search.run(slice);
        return search.result();
    };
    map().exclusions->prepare(map(), areas);
    whole_ = run(map_search_, nav::view{map_.bodies[body_]->owner, areas}, request, 0);
    cells_.clear();
    for (const auto cell : request.goal.cells)
        cells_.push_back(in_world(cell));
    auto moved = request;
    moved.goal.cells = cells_;
    blocks_ = run(world_search_, nav::world_view{world_, body_, areas}, moved, quota);
}

bool world_judge::same_route() const {
    const auto same = [](float a, float b) { return std::bit_cast<uint32_t>(a) == std::bit_cast<uint32_t>(b); };
    return whole_.state == blocks_.state && whole_.status == blocks_.status &&
           std::bit_cast<uint64_t>(whole_.price) == std::bit_cast<uint64_t>(blocks_.price) &&
           whole_.raw_count == blocks_.raw_count &&
           std::ranges::equal(whole_.route, blocks_.route, [&](const auto& a, const auto& b) {
               return in_world(a.cell) == b.cell && same(a.x, b.x) && same(a.z, b.z) && a.incoming == b.incoming;
           });
}

bool world_judge::settle(khaoz_nav_vector& point) const {
    float nearest = std::numeric_limits<float>::infinity();
    float lower = 0.0F;
    bool tied = false;
    for (const auto& grid : map().layers) {
        const auto column = grid.cell_of(point.x, point.z);
        const auto state = column ? grid.cell(column->x, column->z) : nav::cell_state{};
        if (!state.accepted)
            continue;
        const float distance = std::abs(point.y - state.resting);
        if (distance < nearest) {
            nearest = distance;
            lower = state.resting;
            tied = false;
        } else if (distance == nearest) {
            lower = std::min(lower, state.resting);
            tied = true;
        }
    }
    if (tied)
        point.y = lower;
    return tied;
}

answer_difference world_judge::compare(const nav::search_request& request, uint32_t areas, uint64_t quota) {
    ask(request, areas, quota);
    answer_difference result;
    if (!same_route()) {
        // The layer with the smaller number wins a tie in a whole map, so it is asked from the lower stand itself.
        auto lower = request;
        const bool start = settle(lower.start);
        const bool goal = request.goal.kind == nav::goal_kind::point && settle(lower.goal.anchor);
        result.tied = start || goal;
        if (result.tied)
            ask(lower, areas, quota);
        result.route = !same_route();
    }
    result.expanded = whole_.expanded != blocks_.expanded;
    result.certified = whole_.certified != blocks_.certified;
    return result;
}

} // namespace nav_test
