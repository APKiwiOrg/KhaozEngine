#pragma once

#include "nav_level_map.hpp"
#include "nav_world_judge.hpp"
#include "worlddata/nav/block_walk.hpp"

#include <algorithm>
#include <cmath>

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

/// The map as if some blocks had no ground at all, so that no cell is open whose body touches one of their columns.
inline level_map without_ground(level_map map, nav::direction first, std::span<const nav::block_place> blocks) {
    const auto gone = [&](int x, int z) {
        return std::ranges::find(blocks, nav::block_of(x + first.x, z + first.z)) != blocks.end();
    };
    const int reach = static_cast<int>(map.radius / map.cell) + 1;
    const auto away = [&](int columns) { return std::max(0.0, std::abs(columns) - 0.5) * map.cell; };
    const auto touches_gone = [&](int x, int z) {
        for (int dz = -reach; dz <= reach; ++dz)
            for (int dx = -reach; dx <= reach; ++dx)
                if (gone(x + dx, z + dz) && std::hypot(away(dx), away(dz)) <= map.radius)
                    return true;
        return false;
    };
    for (int z = 0; z < map.height; ++z)
        for (int x = 0; x < map.width; ++x) {
            if (!touches_gone(x, z))
                continue;
            // Another body can still reach over a cell that only has no room.
            const auto surfaces = map.captured(x, z);
            for (std::size_t level = 0; level < map.levels.size(); ++level)
                map.at({level, x, z}) = gap;
            if (!gone(x, z))
                map.closed[{x, z}] = surfaces;
        }
    std::erase_if(map.links, [&](const khaoz_nav_link& link) {
        return touches_gone(link.from_x, link.from_z) || touches_gone(link.to_x, link.to_z);
    });
    return map;
}

} // namespace nav_test
