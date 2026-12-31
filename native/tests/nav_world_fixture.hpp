#pragma once

#include "nav_level_map.hpp"
#include "nav_world_judge.hpp"

namespace nav_test {

/// A small map beside its path world with every block loaded.
struct loaded_world {
    held_map held;
    cut_pieces pieces;
    std::shared_ptr<const nav::path_world> world;

    explicit loaded_world(const level_map& map, nav::direction first = {0, 0})
        : held(map, first), pieces(cut_and_read(held.whole)), world(load(pieces)) {}

    [[nodiscard]] khaoz_nav_vector feet(nav::node cell) const {
        return held.whole.bodies[0]->owner->layer_at(cell.layer)->feet(cell.x, cell.z);
    }
    // NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The start comes first, as in the search.
    [[nodiscard]] nav::search_request question(nav::node from, nav::node to, uint32_t limit = 4096) const {
        nav::search_goal goal{};
        goal.anchor = feet(to);
        return {feet(from), goal, limit, false};
    }
};

} // namespace nav_test
