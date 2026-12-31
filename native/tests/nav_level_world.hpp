#pragma once

#include "nav_answer_judge.hpp"
#include "nav_level_judge.hpp"
#include "nav_world_fixture.hpp"

#include <array>
#include <optional>

namespace nav_test {

inline constexpr uint8_t no = KHAOZ_NAV_VERDICT_NO;
inline constexpr uint8_t yes = KHAOZ_NAV_VERDICT_YES;
inline constexpr uint8_t lacks = KHAOZ_NAV_VERDICT_BLOCK;

/// Within a block, over a border, over a corner of four and over a corner of squares.
inline constexpr std::array<nav::direction, 4> places{{{0, 0}, {52, 0}, {53, 60}, {-11, 252}}};

/// Two waypoints as cells of the map, whose layer is a level.
struct map_leg {
    std::optional<nav::node> from;
    nav::node to;
    bool new_level{};
};

/// A small map as a path world, asked in metres from the corner of its first column.
class level_world {
  public:
    explicit level_world(const level_map& map, nav::direction first = {0, 0})
        : loaded_(map, first), cells_(loaded_.held.whole, loaded_.world), world_(loaded_.pieces) {}

    [[nodiscard]] khaoz_worldstore_token token() const noexcept { return world_.value(); }
    [[nodiscard]] khaoz_nav_vector at(float x, float y, float z) const {
        const auto& extent = loaded_.world->extent();
        return {extent.min_x + x, y, extent.min_z + z};
    }
    [[nodiscard]] khaoz_nav_stand stand(nav::node cell) const {
        const auto [rank, x, z] = cells_.in_world(cell);
        return {x, z, static_cast<uint32_t>(rank)};
    }
    /// Without a first waypoint the way begins at the feet.
    [[nodiscard]] khaoz_nav_leg_body body(const map_leg& leg, khaoz_nav_vector feet) const {
        return {leg.from ? stand(*leg.from) : khaoz_nav_stand{0, 0, KHAOZ_NAV_NO_RANK},
                feet.x,
                feet.z,
                {stand(leg.to), leg.new_level ? 1U : 0U},
                feet};
    }
    [[nodiscard]] khaoz_nav_world_verdict ask(const map_leg& leg, khaoz_nav_vector feet) const {
        const auto asked = body(leg, feet);
        khaoz_nav_world_verdict verdict{};
        verdict.verdict = 7;
        REQUIRE(khaoz_nav_world_check_levels(token(), &asked, 1, &verdict) == KHAOZ_OK);
        return verdict;
    }
    /// The answer for feet over the whole map, which has to be the one of today unless the case says otherwise.
    [[nodiscard]] uint8_t on(const map_leg& leg, khaoz_nav_vector feet) const {
        const auto answer = ask(leg, feet).verdict;
        CHECK(answer == static_cast<uint8_t>(today(leg, feet)));
        return answer;
    }
    [[nodiscard]] uint8_t only_new(const map_leg& leg, khaoz_nav_vector feet) const {
        const auto answer = ask(leg, feet).verdict;
        CHECK(answer != static_cast<uint8_t>(today(leg, feet)));
        return answer;
    }
    [[nodiscard]] bool today(const map_leg& leg, khaoz_nav_vector feet) const {
        return layer_at(*loaded_.held.whole.bodies[0]->owner, feet).layer == leg.to.layer;
    }
    [[nodiscard]] const loaded_world& loaded() const noexcept { return loaded_; }
    void change(std::span<const khaoz_nav_block_place> remove) const {
        khaoz_nav_refusal refusal{};
        REQUIRE(khaoz_nav_world_change(token(), nullptr, 0, remove.data(), static_cast<uint32_t>(remove.size()),
                                       &refusal) == KHAOZ_OK);
        REQUIRE(refusal.present == 0);
    }

  private:
    loaded_world loaded_;
    world_judge cells_;
    world_token world_;
};

/// Two storeys, three metres apart.
inline level_map storeys(int width = 24, int height = 9) {
    level_map map(width, height, 2);
    map.fill(0, 0.0F);
    map.fill(1, 3.0F);
    return map;
}

/// A square map can lie as it is, mirrored, with its axes changed over, or turned by 90 degrees.
struct lying {
    bool changed_over, mirrored;

    [[nodiscard]] nav::node of(nav::node cell, int side) const {
        const auto [x, z] = changed_over ? nav::direction{cell.z, cell.x} : nav::direction{cell.x, cell.z};
        return {cell.layer, mirrored ? side - 1 - x : x, z};
    }
    [[nodiscard]] nav::ground_point of(nav::ground_point place, float side) const {
        const auto [x, z] = changed_over ? nav::ground_point{place.z, place.x} : place;
        return {mirrored ? side - x : x, z};
    }
    [[nodiscard]] level_map of(const level_map& map) const {
        auto other = map;
        for (std::size_t level = 0; level < map.levels.size(); ++level)
            for (int z = 0; z < map.width; ++z)
                for (int x = 0; x < map.width; ++x) {
                    const auto cell = of(nav::node{0, x, z}, map.width);
                    other.at({level, cell.x, cell.z}) = map.at({level, x, z});
                }
        return other;
    }
};
inline constexpr std::array<lying, 4> all_ways{{{false, false}, {false, true}, {true, false}, {true, true}}};

/// Asks one question over a world and keeps its route.
struct kept_route {
    search_token search;
    std::array<khaoz_nav_waypoint, 512> waypoints{};
    std::array<khaoz_nav_waypoint_stand, 512> stands{};
    khaoz_nav_vector start;
    khaoz_nav_world_answer answer{};

    kept_route(khaoz_worldstore_token world, khaoz_nav_vector from, khaoz_nav_vector to, double radius) : start(from) {
        khaoz_nav_world_question input{};
        input.byte_size = sizeof(input);
        input.abi_version = khaoz_native_abi_version();
        input.question = point_question(world, search.value, from, to);
        input.question.radius = static_cast<float>(radius);
        input.question.cell_limit = 100'000;
        input.waypoints = waypoints.data();
        input.stands = stands.data();
        input.waypoint_capacity = static_cast<uint32_t>(waypoints.size());
        input.keep_route = 1;
        REQUIRE(khaoz_nav_world_path(&input, &answer) == KHAOZ_OK);
        REQUIRE(answer.answer.state == KHAOZ_NAV_STATE_READY);
        REQUIRE(answer.answer.status == KHAOZ_NAV_STATUS_COMPLETE);
        REQUIRE(answer.route != 0);
    }
    kept_route(const kept_route&) = delete;
    kept_route& operator=(const kept_route&) = delete;
    ~kept_route() { static_cast<void>(khaoz_nav_route_release(answer.route)); }

    [[nodiscard]] uint32_t count() const noexcept { return answer.answer.waypoint_count; }
    [[nodiscard]] khaoz_nav_stand before(uint32_t index) const {
        return index == 0 ? khaoz_nav_stand{0, 0, KHAOZ_NAV_NO_RANK} : stands.at(index - 1).stand;
    }
    [[nodiscard]] bool current() const {
        uint8_t newest = 7;
        REQUIRE(khaoz_nav_route_step(answer.route, &newest) == KHAOZ_OK);
        return newest == 1;
    }
};

} // namespace nav_test
