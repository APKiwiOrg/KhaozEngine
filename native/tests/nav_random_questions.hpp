#pragma once

#include "worlddata/nav/search.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <limits>
#include <random>
#include <vector>

namespace nav_test {

namespace nav = khaoz::worlddata::nav;

/// Questions of every kind around the stands of a map, with some points beside them, outside it or between two levels.
class random_questions {
  public:
    random_questions(const nav::map& map, unsigned seed) : map_(map), random_(seed) {
        for (std::size_t layer = 0; layer < map.layers.size(); ++layer) {
            const auto& grid = map.layers[layer].grid;
            for (int z = 0; z < grid.height; ++z)
                for (int x = 0; x < grid.width; ++x)
                    if (map.layers[layer].cell(x, z).accepted)
                        stands_.push_back({static_cast<int32_t>(layer), x, z});
        }
    }

    [[nodiscard]] bool empty() const { return stands_.empty(); }
    [[nodiscard]] uint32_t areas() {
        if (number(0, 1) == 0)
            return 0;
        // A bit that no surface has still refuses where a footprint finds nothing.
        const auto some = static_cast<uint32_t>(random_()) & map_.known_areas;
        return number(0, 5) == 0 || some == 0 ? some | 1U << 31U : some;
    }
    [[nodiscard]] uint64_t quota() { return std::array<uint64_t, 6>{0, 0, 1, 7, 193, 5000}.at(pick(6)); }

    [[nodiscard]] nav::search_request next() {
        nav::search_request request{};
        const auto from = stands_[pick(stands_.size())];
        request.start = point(from);
        request.walk_only = number(0, 4) == 0;
        request.cell_limit = std::array<uint32_t, 8>{1, 2, 5, 20, 100, 1000, 4096, 100'000}.at(pick(8));
        const auto to = number(0, 2) == 0 ? stands_[pick(stands_.size())] : near(from);
        auto& goal = request.goal;
        const int kind = number(0, 9);
        if (kind < 4) {
            goal.anchor = point(to);
            return request;
        }
        const float cell = map_.layers[0].grid.cell_size;
        goal.anchor = feet(to);
        goal.target = point(to);
        goal.extent = static_cast<float>(number(0, 14)) * cell;
        goal.range = static_cast<float>(number(0, 40)) * 0.25F * cell;
        goal.body_radius = std::max(static_cast<float>(map_.body.radius), 0.1F);
        goal.body_half_height = std::max(static_cast<float>(map_.body.height) * 0.5F, goal.body_radius);
        goal.target_radius = 0.4F;
        goal.target_half_height = 0.9F;
        goal.half_extents = {0.8F, 0.5F, 0.3F};
        const double yaw = number(0, 62) * 0.1;
        goal.yaw_cosine = std::cos(yaw);
        goal.yaw_sine = std::sin(yaw);
        if (kind < 8) {
            goal.kind =
                std::array{nav::goal_kind::capsule, nav::goal_kind::box, nav::goal_kind::reach_point}.at(pick(3));
            return request;
        }
        goal.kind = nav::goal_kind::cells;
        cells_.clear();
        for (int i = number(0, 12); i >= 0; --i)
            if (const auto next = near(to); std::ranges::find(cells_, next) == cells_.end() || number(0, 9) == 0)
                cells_.push_back(next);
        goal.cells = cells_;
        return request;
    }

    /// A point like the ends of a question, and now and then one on the border or the corner of its cell.
    [[nodiscard]] khaoz_nav_vector feet() {
        const auto cell = stands_[pick(stands_.size())];
        auto result = point(cell);
        const auto corner = first_corner(cell);
        const int how = number(0, 9);
        if (how < 3)
            result.x = corner.x;
        if (how > 1 && how < 5)
            result.z = corner.z;
        return result;
    }
    /// A line between two stands near each other, along the border of a cell, through a corner, or without a length.
    [[nodiscard]] khaoz_nav_segment segment() {
        const auto from = stands_[pick(stands_.size())];
        const auto to = close_to(from);
        khaoz_nav_segment result{point(from), point(to)};
        const auto corner = first_corner(from);
        const float cell_size = map_.layers[static_cast<std::size_t>(from.layer)].grid.cell_size;
        const float along = static_cast<float>(number(1, 12)) * 0.5F * cell_size;
        const float across = number(0, 1) == 0 ? along : -along;
        switch (number(0, 7)) {
        case 0:
            result.from.x = result.to.x = corner.x;
            break;
        case 1:
            result.from.z = result.to.z = corner.z;
            break;
        case 2:
            result.from = {corner.x - along, result.from.y, corner.z - across};
            result.to = {corner.x + along, result.to.y, corner.z + across};
            break;
        case 3:
            result.to = result.from;
            break;
        case 4:
            result = {feet(from), feet(to)};
            break;
        default:
            break;
        }
        return result;
    }

  private:
    int number(int low, int high) { return low + static_cast<int>(random_() % static_cast<unsigned>(high - low + 1)); }
    std::size_t pick(std::size_t count) { return random_() % count; }
    [[nodiscard]] khaoz_nav_vector feet(nav::node cell) const {
        return map_.layers[static_cast<std::size_t>(cell.layer)].feet(cell.x, cell.z);
    }
    /// One of the stands within forty cells that a few tries find, on any level.
    nav::node near(nav::node from) {
        for (int i = 0; i < 40; ++i) {
            const nav::node cell{static_cast<int32_t>(pick(map_.layers.size())), from.x + number(-40, 40) / (1 + i / 8),
                                 from.z + number(-40, 40) / (1 + i / 8)};
            if (map_.cell(cell).accepted)
                return cell;
        }
        return from;
    }
    nav::node close_to(nav::node from) {
        for (int i = 0; i < 12; ++i)
            if (const nav::node cell{from.layer, from.x + number(-7, 7), from.z + number(-7, 7)};
                map_.cell(cell).accepted)
                return cell;
        return near(from);
    }
    /// Where the borders of a cell towards lower X and Z meet.
    [[nodiscard]] nav::ground_point first_corner(nav::node cell) const {
        const auto& grid = map_.layers[static_cast<std::size_t>(cell.layer)].grid;
        return {grid.origin_x + static_cast<float>(cell.x) * grid.cell_size,
                grid.origin_z + static_cast<float>(cell.z) * grid.cell_size};
    }
    khaoz_nav_vector point(nav::node cell) {
        const auto& grid = map_.layers[static_cast<std::size_t>(cell.layer)].grid;
        auto at = feet(cell);
        const auto jitter = [&] { return static_cast<float>(number(-1000, 1000)) * 0.0005F * grid.cell_size; };
        const int how = number(0, 19);
        if (how < 4)
            return at;
        if (how < 6) { // Half way between two levels, or beside the border of a cell.
            for (const auto& other : map_.layers)
                if (const auto state = other.cell(cell.x, cell.z); state.accepted && state.resting != at.y)
                    at.y = (at.y + state.resting) * 0.5F;
            at.x = std::nextafter(at.x + 0.5F * grid.cell_size, -std::numeric_limits<float>::infinity());
            return at;
        }
        if (how == 6)
            return {grid.origin_x + static_cast<float>(number(-3, grid.width + 3)) * grid.cell_size, at.y,
                    grid.origin_z + static_cast<float>(number(-3, grid.height + 3)) * grid.cell_size};
        return {at.x + jitter(), at.y + static_cast<float>(number(-300, 300)) * 0.001F, at.z + jitter()};
    }

    const nav::map& map_;
    std::mt19937 random_;
    std::vector<nav::node> stands_, cells_;
};

} // namespace nav_test
