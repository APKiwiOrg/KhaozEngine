#pragma once

#include "nav_level_world.hpp"

#include <array>
#include <cmath>
#include <vector>

namespace nav_test {

inline constexpr uint8_t back = KHAOZ_NAV_VERDICT_BACK;
inline constexpr float ledge_height = 2.5F;
inline constexpr auto back_rule = uint32_t{KHAOZ_NAV_SEGMENT_BACK};
inline constexpr auto walk_rule = uint32_t{KHAOZ_NAV_SEGMENT_WALK};

/// The map without the stands at which a column that the body touches has no room for it.
template <class Room> level_map baked_where(const level_map& map, Room has_room) {
    auto result = map;
    const int reach = static_cast<int>(map.radius / map.cell) + 1;
    const auto away = [&](int columns) { return std::max(0.0, std::abs(columns) - 0.5) * map.cell; };
    const auto rests = [&](nav::direction at, float floor) {
        const auto [x, z] = at;
        for (int dz = -reach; dz <= reach; ++dz)
            for (int dx = -reach; dx <= reach; ++dx) {
                if (std::hypot(away(dx), away(dz)) > map.radius)
                    continue;
                const bool inside = x + dx >= 0 && x + dx < map.width && z + dz >= 0 && z + dz < map.height;
                if (!has_room(inside ? map.captured(x + dx, z + dz) : std::vector<khaoz_nav_surface>{}, floor))
                    return false;
            }
        return true;
    };
    for (std::size_t level = 0; level < map.levels.size(); ++level)
        for (int z = 0; z < map.height; ++z)
            for (int x = 0; x < map.width; ++x)
                if (const float floor = map.at({level, x, z}); !std::isnan(floor) && !rests({x, z}, floor)) {
                    result.at({level, x, z}) = gap;
                    result.closed[{x, z}].push_back({floor, std::numeric_limits<float>::infinity(), 0});
                }
    return result;
}

/// The map as a bake leaves it: a body has no stand where a column that it touches there holds no ground for it.
inline level_map baked(const level_map& map) {
    return baked_where(map, [](const std::vector<khaoz_nav_surface>& column, float floor) {
        return std::ranges::any_of(column, [&](const auto& row) { return std::abs(row.height - floor) <= 0.5F; });
    });
}

/// The same for a body that climbs steep slopes. The face of a step takes the stands beside it.
inline level_map baked_beside_faces(const level_map& map) {
    return baked_where(map, [&](const std::vector<khaoz_nav_surface>& column, float floor) {
        return std::ranges::any_of(column,
                                   [&](const auto& row) { return std::abs(row.height - floor) <= map.reach; }) &&
               std::ranges::none_of(
                   column, [&](const auto& row) { return row.height > floor + 0.3F && row.height < floor + 1.8F; });
    });
}

/// Takes the stand of a cell away and leaves its surface, as something does that no column shows.
inline void hide(level_map& map, int x, int z, std::size_t level = 1) {
    map.closed[{x, z}].push_back({map.at({level, x, z}), std::numeric_limits<float>::infinity(), 0});
    map.at({level, x, z}) = gap;
}

/// Ground with a ledge over it where the columns say so, before the bake.
template <class Where> level_map ledge_where(Where on_ledge, int width = 14, int height = 9) {
    level_map map(width, height, 2);
    for (int z = 0; z < height; ++z)
        for (int x = 0; x < width; ++x)
            map.at({on_ledge(x, z) ? std::size_t{1} : std::size_t{0}, x, z}) = on_ledge(x, z) ? ledge_height : 0.0F;
    return map;
}

/// A ledge with a straight edge at 1.5 m. The first stands on it lie 0.375 m behind the edge.
inline level_map straight_ledge() {
    return ledge_where([](int x, int) { return x >= 6; });
}

/// What both kinds of map say about a body near an edge, which has to be the same.
class edge_world {
  public:
    struct start {
        uint8_t verdict;
        nav::node cell;
        khaoz_nav_vector feet;
    };

    explicit edge_world(const level_map& map, nav::direction first = {0, 0}) : world_(map, first) {}

    [[nodiscard]] khaoz_nav_vector at(float x, float z, float y = ledge_height) const { return world_.at(x, y, z); }
    [[nodiscard]] khaoz_worldstore_token map() const noexcept { return world_.loaded().held.token.value; }
    [[nodiscard]] const level_world& world() const noexcept { return world_; }

    [[nodiscard]] start ask(khaoz_nav_vector feet) const { return ask(feet, map(), world_.token()); }
    // NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The whole map comes first, as everywhere here.
    [[nodiscard]] start ask(khaoz_nav_vector feet, khaoz_worldstore_token whole, khaoz_worldstore_token pieces) const {
        std::array<khaoz_nav_cell, 2> cells{};
        std::array<uint8_t, 2> verdicts{7, 7};
        REQUIRE(khaoz_nav_find_starts(whole, &feet, 1, 0.0F, 0.0F, cells.data(), verdicts.data()) == KHAOZ_OK);
        REQUIRE(khaoz_nav_find_starts(pieces, &feet, 1, 0.0F, 0.0F, &cells[1], &verdicts[1]) == KHAOZ_OK);
        CHECK(verdicts[0] == verdicts[1]);
        const auto& [layer, x, z, resting] = cells[0];
        if (verdicts[0] == back) {
            const auto stand = world_.stand({layer, x, z});
            CHECK(stand.x == cells[1].x);
            CHECK(stand.z == cells[1].z);
            CHECK(static_cast<int32_t>(stand.rank) == cells[1].layer);
            CHECK(resting.y == cells[1].feet.y);
        }
        return {verdicts[0], {layer, x, z}, resting};
    }
    /// The cell to which a body goes back.
    [[nodiscard]] std::optional<nav::node> place(khaoz_nav_vector feet) const {
        const auto found = ask(feet);
        return found.verdict == back ? std::optional(found.cell) : std::nullopt;
    }
    [[nodiscard]] bool allows(uint32_t rule, khaoz_nav_vector from, khaoz_nav_vector to) const {
        const khaoz_nav_segment step{from, to};
        std::array<uint8_t, 2> verdicts{7, 7};
        REQUIRE(khaoz_nav_check_segments(map(), rule, &step, 1, verdicts.data()) == KHAOZ_OK);
        REQUIRE(khaoz_nav_check_segments(world_.token(), rule, &step, 1, &verdicts[1]) == KHAOZ_OK);
        CHECK(verdicts[0] == verdicts[1]);
        return verdicts[0] == yes;
    }
    /// A question over the whole map or over its blocks.
    [[nodiscard]] khaoz_nav_question question(bool pieces, khaoz_worldstore_token search, khaoz_nav_vector from,
                                              khaoz_nav_vector to) const {
        auto result = point_question(pieces ? world_.token() : map(), search, from, to);
        result.radius = 0.2F;
        return result;
    }

  private:
    level_world world_;
};

/// Walks a body back in short steps until it is on its stand.
inline void come_back(const edge_world& world, khaoz_nav_vector feet) {
    const auto goal = world.ask(feet).feet;
    const auto away = [&](khaoz_nav_vector at) { return std::hypot(goal.x - at.x, goal.z - at.z); };
    for (int steps = 0; away(feet) > 0.0F; ++steps) {
        REQUIRE(steps < 20);
        const float part = std::min(1.0F, 0.07F / away(feet));
        const khaoz_nav_vector next{part == 1.0F ? goal.x : feet.x + (goal.x - feet.x) * part, goal.y,
                                    part == 1.0F ? goal.z : feet.z + (goal.z - feet.z) * part};
        const bool stands = world.ask(feet).verdict == yes;
        CHECK(world.allows(stands ? walk_rule : back_rule, feet, next));
        CHECK_FALSE(world.allows(stands ? back_rule : walk_rule, feet, next));
        feet = next;
    }
    CHECK(world.ask(feet).verdict == yes);
}

} // namespace nav_test
