#include "environment.hpp"
#include "nav_level_world.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <iostream>
#include <random>
#include <vector>

namespace {

namespace nav = nav_test::nav;
using nav_test::gap;
using nav_test::level_map;
using nav_test::nav::node;

constexpr float step = 0.4F;

/// A place in cells, whole numbers in the middle of each.
struct cell_point {
    double x, z;
};

cell_point middle_of(int x, int z) noexcept { return {static_cast<double>(x), static_cast<double>(z)}; }

/// Floors over each other that rise and fall alike, with patches where one of them or both carry no stand.
struct relief {
    float along_x, along_z, between;
    int floors;

    [[nodiscard]] float height(int floor, cell_point at) const noexcept {
        const auto wave = [](double at) { return std::abs(std::remainder(at, 16.0)); };
        return static_cast<float>(along_x * wave(at.x) + along_z * wave(at.z)) + between * static_cast<float>(floor);
    }
};

struct follow_counts {
    std::size_t taken{}, late{}, wrong_yes{}, staying{}, off{};
    std::vector<int> ticks; ///< From the first tick on which a waypoint could have been taken.
};

/// Bodies that follow routes and drift to the side, also over columns without a stand. The floor that carries one
/// never changes, so no height has to say on which it is.
class follower {
  public:
    static constexpr int width = 64, depth = 40;
    static constexpr float accept = 0.6F;
    static constexpr int patience = 40;

    follower(const relief& floors, float body_height, const std::mt19937& random)
        : floors_(floors), random_(random), map_(make(body_height)), world_(map_, {40, 50}) {}

    void walk(int routes, follow_counts& counts) {
        for (int i = 0; i < routes; ++i) {
            const node from = any_stand();
            const node to = any_stand();
            if (from.layer == to.layer)
                walk(from, to, counts);
        }
    }

  private:
    [[nodiscard]] int any(int low, int high) { return std::uniform_int_distribution<int>(low, high)(random_); }

    [[nodiscard]] level_map make(float body_height) {
        level_map map(width, depth, static_cast<std::size_t>(floors_.floors));
        map.radius = 0.2;
        map.body_height = body_height;
        map.step = step;
        for (int floor = 0; floor < floors_.floors; ++floor)
            for (int z = 0; z < depth; ++z)
                for (int x = 0; x < width; ++x)
                    map.at({static_cast<std::size_t>(floor), x, z}) = floors_.height(floor, middle_of(x, z));
        for (int patch = 0; patch < 60; ++patch) {
            const int first_x = any(0, width - 1), first_z = any(0, depth - 1);
            const int long_x = any(1, 3), long_z = any(1, 6);
            const int closed = any(-1, floors_.floors - 1);
            const bool captured = any(0, 3) != 0;
            for (int z = first_z; z < std::min(first_z + long_z, depth); ++z)
                for (int x = first_x; x < std::min(first_x + long_x, width); ++x)
                    for (int floor = 0; floor < floors_.floors; ++floor)
                        if (float& at = map.at({static_cast<std::size_t>(floor), x, z});
                            (closed < 0 || closed == floor) && !std::isnan(at)) {
                            if (captured)
                                map.closed[{x, z}].push_back({at, 9.0F, 0});
                            at = gap;
                        }
        }
        return map;
    }

    [[nodiscard]] node any_stand() {
        for (;;) {
            const node cell{any(0, floors_.floors - 1), any(0, width - 1), any(0, depth - 1)};
            if (!std::isnan(map_.at({static_cast<std::size_t>(cell.layer), cell.x, cell.z})))
                return cell;
        }
    }

    /// Whether anything of a floor lies in the column of a point.
    [[nodiscard]] bool carries(int floor, cell_point at) const {
        const int column = static_cast<int>(std::lround(at.x)), row = static_cast<int>(std::lround(at.z));
        if (column < 0 || row < 0 || column >= width || row >= depth)
            return false;
        const float height = floors_.height(floor, middle_of(column, row));
        return std::ranges::any_of(map_.captured(column, row),
                                   [&](const auto& surface) { return surface.height == height; });
    }
    [[nodiscard]] khaoz_nav_vector feet(int floor, cell_point at) const {
        return world_.at(static_cast<float>((at.x + 0.5) * map_.cell), floors_.height(floor, at),
                         static_cast<float>((at.z + 0.5) * map_.cell));
    }

    void walk(node from, node to, follow_counts& counts) {
        nav_test::search_token search;
        std::array<khaoz_nav_waypoint, 256> waypoints{};
        std::array<khaoz_nav_waypoint_stand, 256> stands{};
        khaoz_nav_world_question input{};
        input.byte_size = sizeof(input);
        input.abi_version = khaoz_native_abi_version();
        const auto start = feet(from.layer, middle_of(from.x, from.z));
        input.question =
            nav_test::point_question(world_.token(), search.value, start, feet(to.layer, middle_of(to.x, to.z)));
        input.question.radius = 0.2F;
        input.question.cell_limit = 100'000;
        input.waypoints = waypoints.data();
        input.stands = stands.data();
        input.waypoint_capacity = static_cast<uint32_t>(waypoints.size());
        khaoz_nav_world_answer answer{};
        REQUIRE(khaoz_nav_world_path(&input, &answer) == KHAOZ_OK);
        if (answer.answer.status != KHAOZ_NAV_STATUS_COMPLETE)
            return;

        // In cells of the map. A tenth of a metre a tick is 0.4 of a cell.
        double x = from.x, z = from.z;
        std::uniform_real_distribution<double> sway(-0.35, 0.35), shove(-2.5, 2.5);
        khaoz_nav_stand before{0, 0, KHAOZ_NAV_NO_RANK};
        for (uint32_t i = 0; i < answer.answer.waypoint_count; before = stands.at(i++).stand) {
            const double to_x = stands.at(i).stand.x - 40, to_z = stands.at(i).stand.z - 50;
            for (int waited = 0, ticks = 0;; ++ticks) {
                const double away = std::hypot(to_x - x, to_z - z);
                if (away * map_.cell <= accept) {
                    if (ask(from.layer, {before, start.x, start.z, stands.at(i), feet(from.layer, {x, z}), 0, {}},
                            {x, z}, counts)) {
                        ++counts.taken;
                        counts.late += static_cast<std::size_t>(waited > 0);
                        counts.ticks.push_back(waited);
                        break;
                    }
                    ++waited;
                }
                if (waited > patience) {
                    ++counts.staying;
                    std::cout << "FOLLOW   stays between " << floors_.between << " slopes " << floors_.along_x << ' '
                              << floors_.along_z << " waypoint " << to_x << ' ' << to_z << " on " << from.layer
                              << " feet " << x << ' ' << z << '\n';
                    return;
                }
                if (ticks > 2000)
                    return;
                const double part = away < 0.4 ? 1.0 : 0.4 / away;
                const double on_x = x + (to_x - x) * part, on_z = z + (to_z - z) * part;
                const double side = any(0, 5) == 0 ? shove(random_) : sway(random_);
                const double off_x = on_x - (away > 0.0 ? (to_z - z) / away : 0.0) * side;
                const double off_z = on_z + (away > 0.0 ? (to_x - x) / away : 0.0) * side;
                if (carries(from.layer, {off_x, off_z}))
                    x = off_x, z = off_z;
                else
                    x = on_x, z = on_z;
            }
        }
    }

    /// Asks for the body, and for others at the same place on every other floor, which are not on the level of the leg.
    [[nodiscard]] bool ask(int own, khaoz_nav_leg_body body, cell_point at, follow_counts& counts) const {
        bool on = false;
        const bool stands = !std::isnan(map_.at(
            {static_cast<std::size_t>(own), static_cast<int>(std::lround(at.x)), static_cast<int>(std::lround(at.z))}));
        counts.off += static_cast<std::size_t>(!stands);
        for (int floor = 0; floor < floors_.floors; ++floor) {
            if (floor != own && !carries(floor, at))
                continue;
            body.feet = feet(floor, at);
            khaoz_nav_world_verdict verdict{};
            REQUIRE(khaoz_nav_world_check_levels(world_.token(), &body, 1, &verdict) == KHAOZ_OK);
            if (floor == own) {
                on = verdict.verdict == nav_test::yes;
            } else if (verdict.verdict == nav_test::yes) {
                ++counts.wrong_yes;
                std::cout << "FOLLOW   wrong yes between " << floors_.between << " slopes " << floors_.along_x << ' '
                          << floors_.along_z << " leg on " << own << " to " << body.to.stand.x - 40 << ' '
                          << body.to.stand.z - 50 << " body on " << floor << " at " << at.x << ' ' << at.z << " height "
                          << body.feet.y << '\n';
            }
        }
        return on;
    }

    relief floors_;
    std::mt19937 random_;
    level_map map_;
    nav_test::level_world world_;
};

} // namespace

TEST_SUITE("nav_world_levels_diagnostic") {

    TEST_CASE("bodies follow routes over floors above each other and take a waypoint when the answer is yes") {
        const auto routes = khaoz::test::env_value("KHAOZ_NAV_LEVEL_FOLLOW");
        if (routes.empty())
            return;
        for (const float height : {0.4F, 0.5F, 0.8F, 1.8F})
            for (const float between : {0.45F, 0.5F, 0.55F, 0.65F, 0.8F, 1.0F, 1.5F, 2.0F, 3.0F}) {
                if (between < height)
                    continue;
                follow_counts counts;
                unsigned seed = 1;
                for (const auto& [along_x, along_z] :
                     {std::pair{0.0F, 0.0F}, {0.1F, 0.05F}, {0.3F, 0.0F}, {0.2F, 0.2F}})
                    for (const int floors : {2, 4})
                        follower({along_x, along_z, between, floors}, height, std::mt19937{seed++})
                            .walk(std::stoi(routes), counts);
                CHECK(counts.wrong_yes == 0);
                CHECK(counts.staying == 0);
                std::ranges::sort(counts.ticks);
                std::vector<int> late(std::ranges::upper_bound(counts.ticks, 0), counts.ticks.end());
                std::cout << "FOLLOW body " << height / step << " steps between " << between << " taken "
                          << counts.taken << " late " << counts.late << " middle of these "
                          << (late.empty() ? 0 : late[late.size() / 2]) << " most " << (late.empty() ? 0 : late.back())
                          << " over columns without a stand " << counts.off << " wrong yes " << counts.wrong_yes
                          << " staying " << counts.staying << '\n';
            }
    }
}
