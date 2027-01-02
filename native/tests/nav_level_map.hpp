#pragma once

#include "nav_piece_judge.hpp"

#include <algorithm>
#include <cmath>
#include <limits>
#include <map>
#include <utility>
#include <vector>

namespace nav_test {

inline constexpr float gap = std::numeric_limits<float>::quiet_NaN();

struct level_place {
    std::size_t level;
    int x, z;
};

/// Levels of walkable heights over one capture, made into a baked map.
struct level_map {
    float cell{0.25F};
    double step{0.4};
    double radius{0.2};
    double reach{0.5}; ///< How far a surface may lie above or below the feet, more where the body climbs steep slopes.
    double climb{0.0}; ///< How far a walk to the next cell leads up or down on a steep slope, where more than a step.
    double body_height{1.8};
    float lift{};                          ///< How far a body rests above each surface, as a capsule does on a slope.
    std::vector<std::vector<float>> lifts; ///< The same for each cell of each level, in place of the one for all.

    int width, height;
    nav::direction first{}; ///< Its first column in the world that it is a window of.
    std::vector<std::vector<float>> levels;
    std::map<std::pair<int, int>, uint32_t> areas; ///< Of every surface in a column.
    std::vector<khaoz_nav_link> links;
    /// Surfaces that no body may stand on.
    std::map<std::pair<int, int>, std::vector<khaoz_nav_surface>> closed;
    /// Columns that the body reads in place of the captured ones.
    std::map<std::pair<int, int>, std::vector<khaoz_nav_surface>> replaced;

    // NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The width comes first, as in every map description.
    level_map(int columns, int rows, std::size_t count = 1) : width(columns), height(rows), levels(count) {
        for (auto& level : levels)
            level.assign(cells(), gap);
    }

    [[nodiscard]] std::size_t cells() const {
        return static_cast<std::size_t>(width) * static_cast<std::size_t>(height);
    }
    [[nodiscard]] std::size_t index(int x, int z) const {
        return static_cast<std::size_t>(z) * static_cast<std::size_t>(width) + static_cast<std::size_t>(x);
    }
    float& at(const level_place& place) { return levels[place.level][index(place.x, place.z)]; }
    [[nodiscard]] float at(const level_place& place) const { return levels[place.level][index(place.x, place.z)]; }
    void fill(std::size_t level, float floor) { std::ranges::fill(levels[level], floor); }

    void link(uint8_t kind, const level_place& from, const level_place& to) {
        const auto along = [this](int a, int b) { return static_cast<float>(std::abs(a - b)) * cell; };
        const float walked = along(from.x, to.x) + along(from.z, to.z);
        const float price = walked + std::abs(at(from) - at(to));
        links.push_back({static_cast<int32_t>(from.level),
                         from.x,
                         from.z,
                         static_cast<int32_t>(to.level),
                         to.x,
                         to.z,
                         price,
                         0,
                         kind,
                         0,
                         {}});
    }
    /// The same world with only these columns captured, and the links that stay among them.
    [[nodiscard]] level_map window(nav::direction from, nav::direction size) const {
        level_map part(size.x, size.z, levels.size());
        part.cell = cell;
        part.step = step;
        part.radius = radius;
        part.reach = reach;
        part.climb = climb;
        part.body_height = body_height;
        part.lift = lift;
        part.first = {first.x + from.x, first.z + from.z};
        const auto inside = [&](int x, int z) { return x >= 0 && x < size.x && z >= 0 && z < size.z; };
        for (std::size_t level = 0; level < levels.size(); ++level)
            for (int z = 0; z < size.z; ++z)
                for (int x = 0; x < size.x; ++x)
                    part.at({level, x, z}) = at({level, x + from.x, z + from.z});
        for (const auto& [column, area] : areas)
            if (inside(column.first - from.x, column.second - from.z))
                part.areas[{column.first - from.x, column.second - from.z}] = area;
        for (auto row : links) {
            row.from_x -= from.x;
            row.to_x -= from.x;
            row.from_z -= from.z;
            row.to_z -= from.z;
            if (inside(row.from_x, row.from_z) && inside(row.to_x, row.to_z))
                part.links.push_back(row);
        }
        return part;
    }
    /// Stairs in both directions.
    void stair(const level_place& a, const level_place& b) {
        link(KHAOZ_NAV_LINK_STAIR, a, b);
        link(KHAOZ_NAV_LINK_STAIR, b, a);
    }

    [[nodiscard]] std::vector<khaoz_nav_surface> captured(int x, int z) const {
        std::vector<khaoz_nav_surface> column;
        const auto area = areas.find({x, z});
        for (std::size_t level = 0; level < levels.size(); ++level)
            if (const float y = at({level, x, z}); !std::isnan(y))
                column.push_back({y, std::numeric_limits<float>::infinity(), area == areas.end() ? 0 : area->second});
        if (const auto more = closed.find({x, z}); more != closed.end())
            column.insert(column.end(), more->second.begin(), more->second.end());
        std::ranges::sort(column, {}, &khaoz_nav_surface::height);
        const auto twice = std::ranges::unique(column, {}, &khaoz_nav_surface::height);
        column.erase(twice.begin(), twice.end());
        for (std::size_t i = 0; i + 1 < column.size(); ++i)
            column[i].headroom = column[i + 1].height - column[i].height;
        return column;
    }

    struct capture_rows {
        std::vector<uint32_t> starts{0};
        std::vector<khaoz_nav_surface> surfaces;
        khaoz_nav_columns columns{};
    };
    [[nodiscard]] capture_rows capture(bool with_replaced) const {
        capture_rows rows;
        for (int z = 0; z < height; ++z)
            for (int x = 0; x < width; ++x) {
                const auto own = replaced.find({x, z});
                const auto column = with_replaced && own != replaced.end() ? own->second : captured(x, z);
                rows.surfaces.insert(rows.surfaces.end(), column.begin(), column.end());
                rows.starts.push_back(static_cast<uint32_t>(rows.surfaces.size()));
            }
        rows.columns = {rows.starts.data(),
                        rows.surfaces.data(),
                        width,
                        height,
                        static_cast<float>(first.x) * cell,
                        static_cast<float>(first.z) * cell,
                        static_cast<float>(first.x + width) * cell,
                        static_cast<float>(first.z + height) * cell,
                        cell,
                        0};
        return rows;
    }

    /// A step leads to each neighbour of the same level within the step height, corners not asked.
    [[nodiscard]] uint8_t steps(const level_place& from) const {
        unsigned bits = 0;
        const float here = at(from);
        for (std::size_t to = 0; to < nav::directions.size() && !std::isnan(here); ++to) {
            const int x = from.x + nav::directions[to].x;
            const int z = from.z + nav::directions[to].z;
            if (x < 0 || z < 0 || x >= width || z >= height)
                continue;
            if (const float there = at({from.level, x, z});
                !std::isnan(there) && std::abs(there - here) <= static_cast<float>(std::max(step, climb)))
                bits |= 1U << to;
        }
        return static_cast<uint8_t>(bits);
    }

    /// Order names the level that each layer of the map takes. Links go in backwards when it is not the plain order.
    [[nodiscard]] khaoz_worldstore_token create(std::vector<std::size_t> order = {}) const {
        const bool plain = order.empty();
        for (std::size_t level = 0; plain && level < levels.size(); ++level)
            order.push_back(level);
        std::vector<std::vector<uint16_t>> clearance;
        std::vector<std::vector<uint8_t>> accepted, exits;
        std::vector<std::vector<float>> resting;
        std::vector<khaoz_nav_layer> layers;
        for (const auto level : order) {
            auto& lifted = resting.emplace_back(levels[level]);
            for (std::size_t i = 0; i < lifted.size(); ++i)
                lifted[i] += lifts.empty() ? lift : lifts[level][i];
            auto& open = clearance.emplace_back();
            auto& stands = accepted.emplace_back();
            auto& leaves = exits.emplace_back();
            stands.reserve(cells());
            open.reserve(cells());
            leaves.reserve(cells());
            for (int z = 0; z < height; ++z)
                for (int x = 0; x < width; ++x) {
                    stands.push_back(static_cast<uint8_t>(!std::isnan(at({level, x, z}))));
                    open.push_back(stands.back());
                    leaves.push_back(steps({level, x, z}));
                }
        }
        layers.reserve(order.size());
        for (std::size_t i = 0; i < order.size(); ++i)
            layers.push_back({width, height, cell, static_cast<float>(first.x) * cell,
                              static_cast<float>(first.z) * cell, 0.0F, -100.0F, 100.0F, 1.0F, 0.0F, 1.0, 0.0,
                              clearance[i].data(), levels[order[i]].data(), resting[i].data(), accepted[i].data(),
                              exits[i].data()});
        auto renamed = links;
        const auto layer_of = [&](int32_t level) {
            return static_cast<int32_t>(std::ranges::find(order, static_cast<std::size_t>(level)) - order.begin());
        };
        for (auto& link : renamed) {
            link.from_layer = layer_of(link.from_layer);
            link.to_layer = layer_of(link.to_layer);
        }
        if (!plain)
            std::ranges::reverse(renamed);
        const auto rows = capture(true);
        khaoz_nav_map_desc input{};
        input.byte_size = sizeof(input);
        input.abi_version = khaoz_native_abi_version();
        input.layers = layers.data();
        input.links = renamed.data();
        input.columns = rows.columns;
        input.body = {radius, body_height, reach, step, 0, 0, 0, {}};
        input.layer_count = static_cast<uint32_t>(layers.size());
        input.link_count = static_cast<uint32_t>(renamed.size());
        khaoz_worldstore_token map = 0;
        REQUIRE(khaoz_nav_map_create(&input, &map) == KHAOZ_OK);
        return map;
    }
};

/// A small map in native storage, alone in a path world.
struct held_map {
    nav_test::token token;
    whole_map whole;

    explicit held_map(const level_map& map, nav::direction first = {0, 0}, std::vector<std::size_t> order = {}) {
        token.value = map.create(std::move(order));
        whole = {{token.hold()}, {}, {}, first, {}};
    }
};

/// Ground with a bridge of one level over it: a ramp, a deck three metres up and a ramp down.
inline level_map footbridge() {
    level_map map(24, 9, 2);
    map.fill(0, 0.0F);
    for (int x = 2; x < 22; ++x) {
        const int up = std::min({x - 1, 22 - x, 8});
        map.at({1, x, 4}) = static_cast<float>(up) * 0.375F;
        // Where the ramp starts there is no ground under it.
        if (up < 5)
            map.at({0, x, 4}) = gap;
    }
    for (const int x : {2, 21}) {
        const int beside = x == 2 ? 1 : 22;
        map.stair({0, beside, 4}, {1, x, 4});
    }
    return map;
}

} // namespace nav_test
