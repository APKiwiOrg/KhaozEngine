#include "nav_level_world.hpp"

#include <algorithm>
#include <array>
#include <span>
#include <string>
#include <utility>
#include <vector>

namespace {

using nav_test::all_ways;
using nav_test::footbridge;
using nav_test::gap;
using nav_test::level_map;
using nav_test::no;
using nav_test::storeys;
using nav_test::yes;
using nav_test::nav::node;

/// On the level of the leg or not, but nothing in the column of the feet says it.
constexpr uint8_t unsaid = 0x10;
constexpr uint8_t unsaid_yes = unsaid | yes;
constexpr uint8_t unsaid_no = unsaid | no;

struct height_case {
    nav_test::map_leg leg;
    float x, y, z;
    uint8_t right;
};

struct case_field {
    std::string name;
    level_map map;
    std::vector<height_case> rows;
};

struct body_shape {
    double radius, height, step{0.4};
};

void set_body(level_map& map, const body_shape& body) {
    map.radius = body.radius;
    map.body_height = body.height;
    map.step = body.step;
}

level_map slope_of(level_map map, float along_x, float along_z, int from_z = 0) {
    for (int z = 0; z < map.height; ++z)
        for (int x = 0; x < map.width; ++x)
            map.at({0, x, z}) = along_x * static_cast<float>(x) + along_z * static_cast<float>(z - from_z);
    return map;
}

/// A second level all over the lowest one, this far above it.
level_map with_deck(level_map map, float above) {
    for (std::size_t i = 0; i < map.cells(); ++i)
        map.levels[1][i] = map.levels[0][i] + above;
    return map;
}

level_map pier(bool replaced) {
    auto map = storeys();
    map.at({0, 10, 5}) = map.at({0, 14, 5}) = gap;
    map.closed[{10, 5}] = {{0.0F, 3.0F, 0}};
    if (replaced)
        map.replaced[{10, 5}] = {{0.0F, 2.9F, 0}, {2.9F, 9.0F, 0}};
    return map;
}

level_map rim(double step) {
    auto map = storeys();
    map.step = step;
    for (int x = 0; x < map.width; ++x)
        for (int z = 5; z < map.height; ++z) {
            map.at({1, x, z}) = gap;
            if (z == 5 && step > 0.0)
                map.closed[{x, z}] = {{3.0F, 9.0F, 0}};
        }
    return map;
}

level_map behind_rail(float other, bool adjacent) {
    level_map map(24, 9, 3);
    map.fill(0, 0.0F);
    for (int x = 0; x < map.width; ++x)
        for (int z = 0; z < map.height; ++z) {
            if (z < 5)
                map.at({1, x, z}) = 3.0F;
            if (z > 5 || (z == 5 && adjacent))
                map.at({2, x, z}) = other;
        }
    return map;
}

level_map slope_around_hole() {
    auto map = slope_of(level_map(12, 12), 0.35F, -0.35F);
    for (float& height : map.levels[0])
        height += 4.0F;
    for (const int x : {5, 6})
        for (const int z : {5, 6})
            map.at({0, x, z}) = gap;
    return map;
}

level_map nearly_level(float lower) {
    auto map = storeys();
    map.fill(0, lower);
    map.fill(1, 1.0F);
    map.lift = 0.25F;
    return map;
}

level_map one_way_open(int open) {
    auto map = storeys(12, 12);
    map.levels.emplace_back(map.cells(), gap);
    const auto close = [&](int x, int z) {
        map.at({1, x, z}) = gap;
        map.at({2, x, z}) = 3.0F;
    };
    if (open != 0)
        close(5, 5);
    if (open != 1)
        for (const auto& [x, z] : {std::pair{5, 4}, {6, 4}, {6, 5}})
            close(x, z);
    if (open != 2)
        for (const auto& [x, z] : {std::pair{4, 5}, {4, 6}, {5, 6}})
            close(x, z);
    return map;
}

/// Two floors that slope alike. In one row of columns neither of them carries a stand.
level_map sloping_pair(const body_shape& body, float apart) {
    auto map = with_deck(slope_of(level_map(24, 12, 2), 0.0F, 0.2F, 5), apart);
    set_body(map, body);
    for (int x = 0; x < map.width; ++x) {
        map.at({0, x, 5}) = map.at({1, x, 5}) = gap;
        map.closed[{x, 5}] = {{0.0F, apart, 0}, {apart, 9.0F, 0}};
    }
    return map;
}

level_map ramp(const body_shape& body, float slope) {
    auto map = slope_of(level_map(24, 9), slope, 0.0F);
    set_body(map, body);
    return map;
}

level_map platform(const body_shape& body) {
    level_map map(24, 14);
    map.fill(0, 0.0F);
    set_body(map, body);
    for (int x = 8; x < 14; ++x)
        for (int z = 5; z < 10; ++z) {
            map.at({0, x, z}) = 0.375F;
            map.closed[{x, z}] = {{0.0F, 0.375F, 0}};
        }
    return map;
}

level_map two_slopes(const body_shape& body, float apart) {
    level_map map(16, 16, 2);
    set_body(map, body);
    for (int x = 0; x < map.width; ++x)
        for (int z = 0; z < map.height; ++z)
            map.at({0, x, z}) = 0.19F * static_cast<float>(x + z);
    return with_deck(map, apart);
}

level_map sloping_deck() {
    auto map = storeys();
    map.radius = 0.1;
    for (int x = 0; x < map.width; ++x)
        for (int z = 0; z < map.height; ++z)
            map.at({0, x, z}) = 0.2F * static_cast<float>(x - 10);
    map = with_deck(map, 1.875F);
    map.at({0, 10, 5}) = gap;
    map.closed[{10, 5}] = {{0.0F, 1.875F, 0}};
    return map;
}

level_map low_deck(const body_shape& body, bool captured) {
    auto map = storeys();
    set_body(map, body);
    const auto deck = static_cast<float>(body.height);
    map.fill(1, deck);
    map.at({0, 10, 5}) = gap;
    if (captured)
        map.closed[{10, 5}] = {{0.0F, deck, 0}};
    return map;
}

level_map low_corner(const body_shape& body, int closed_ways) {
    auto map = storeys(12, 12);
    set_body(map, body);
    const auto deck = static_cast<float>(body.height) + 0.05F;
    map.fill(1, deck);
    map.levels.emplace_back(map.cells(), gap);
    const auto change = [&](int x, int z) {
        map.at({1, x, z}) = gap;
        map.at({2, x, z}) = deck;
    };
    change(5, 4);
    if (closed_ways != 0)
        change(4, 5);
    for (const int x : {5, 6}) {
        map.at({1, x, 5}) = map.at({0, x, 5}) = gap;
        map.closed[{x, 5}] = {{0.0F, deck, 0}, {deck, 9.0F, 0}};
    }
    return map;
}

/// From one of its columns the corner beside it lies one and a half steps down.
level_map spiral_of_steps(const body_shape& body) {
    auto map = footbridge();
    set_body(map, body);
    map.lift = 0.03F;
    map.at({0, 16, 1}) = 1.17F;
    map.at({0, 17, 1}) = 0.78F;
    map.at({0, 17, 2}) = 0.39F;
    return map;
}

level_map holed_deck() {
    auto map = storeys();
    map.at({1, 10, 5}) = gap;
    return map;
}

level_map beside_wall() {
    auto map = storeys();
    for (int x = 0; x < map.width; ++x)
        for (int z = 5; z < map.height; ++z)
            map.at({0, x, z}) = map.at({1, x, z}) = gap;
    return map;
}

level_map ledge_over_ground() {
    level_map map(24, 9);
    map.fill(0, 0.0F);
    map.closed[{10, 5}] = {{4.0F, 9.0F, 0}};
    return map;
}

level_map slope_with_corner() {
    auto map = slope_of(level_map(24, 9), 0.25F, 0.0F);
    map.at({0, 11, 5}) = map.at({0, 11, 6}) = gap;
    return map;
}

level_map end_of_slope(float height) {
    auto map = storeys();
    map.fill(1, height);
    map.at({0, 10, 5}) = gap;
    map.closed[{10, 5}] = {{0.0F, height, 0}};
    return map;
}

level_map over_edge() {
    auto map = storeys();
    for (int x = 0; x < map.width; ++x)
        for (int z = 5; z < map.height; ++z)
            map.at({1, x, z}) = gap;
    return map;
}

struct low_floors {
    float cell, apart;
};

/// Two floors with little more between them than the body needs.
level_map low_room(const low_floors& floors) {
    auto map = storeys();
    map.cell = floors.cell;
    set_body(map, {0.15, 0.4});
    map.fill(1, floors.apart);
    return map;
}

/// The ground under the floor, or right above it, is captured, and the body does not fit there.
level_map beside_closed_ground(float height, body_shape body = {0.4, 1.0}) {
    level_map map(24, 9);
    set_body(map, body);
    map.fill(0, height);
    for (int x = 0; x < map.width; ++x)
        for (int z = 0; z < map.height; ++z)
            map.closed[{x, z}] = {{0.0F, height > 0.0F ? height : 9.0F, 0}};
    return map;
}

/// The level falls by a step for each cell, and the ground under it, which leaves no room, falls with it.
level_map slope_over_closed_ground() {
    level_map map(24, 9);
    set_body(map, {0.2, 0.6});
    for (int x = 0; x < map.width; ++x)
        for (int z = 0; z < map.height; ++z) {
            const float floor = 10.0F - 0.4F * static_cast<float>(x - 10);
            map.at({0, x, z}) = floor;
            map.closed[{x, z}] = {{floor - 0.4F, 0.4F, 0}};
        }
    return map;
}

/// A strip of its own level lies beside the ground, a step higher.
level_map strip_beside_ground() {
    level_map map(24, 9, 2);
    map.fill(0, 0.0F);
    for (int x = 0; x < map.width; ++x) {
        map.at({0, x, 4}) = map.at({0, x, 6}) = gap;
        map.at({1, x, 4}) = 0.3F;
    }
    return map;
}

struct slope_pair {
    float cell, lift;
    float rise; ///< For each cell along X and along Z.
    float apart;
};

/// Two floors that slope along both axes. A row and a line of columns across it have the surfaces alone.
level_map crossed_slopes(const slope_pair& floors) {
    const auto [cell, lift, rise, apart] = floors;
    auto map = storeys();
    map.cell = cell;
    map.body_height = 0.5;
    map.lift = lift;
    for (int z = 0; z < map.height; ++z)
        for (int x = 0; x < map.width; ++x) {
            const float low = cell * 5.0F + rise * static_cast<float>(x + z - 14);
            const bool stands = x != 11 && z != 5;
            map.at({0, x, z}) = stands ? low : gap;
            map.at({1, x, z}) = stands ? low + apart : gap;
            if (!stands)
                map.closed[{x, z}] = {{low, apart, 0}, {low + apart, 9.0F, 0}};
        }
    return map;
}

level_map many_floors_below() {
    auto map = storeys();
    map.body_height = 0.5;
    map.fill(0, -0.2F);
    map.fill(1, 0.35F);
    map.at({0, 10, 5}) = map.at({1, 10, 5}) = gap;
    auto& floors = map.closed[{10, 5}];
    for (int below = 32; below > 0; --below)
        floors.push_back({static_cast<float>(-below), 0.4F, 0});
    floors.push_back({0.0F, 0.55F, 0});
    floors.push_back({0.55F, 9.0F, 0});
    return map;
}

level_map splitting_deck() {
    auto map = storeys();
    map.body_height = 0.5;
    map.at({1, 10, 5}) = map.at({1, 10, 6}) = gap;
    map.closed[{10, 5}] = {{2.75F, 0.5F, 0}, {3.25F, 9.0F, 0}};
    map.closed[{10, 6}] = {{2.75F, 9.0F, 0}};
    return map;
}

/// Feet at places where an earlier rule or a proposal for one was wrong, or could have been.
std::vector<case_field> height_cases() {
    return {
        {"pier under a deck",
         pier(false),
         {
             {{node{0, 2, 4}, {0, 10, 4}}, 2.6F, 0.0F, 1.3F, unsaid_yes},
             {{node{1, 2, 4}, {1, 10, 4}}, 2.6F, 0.0F, 1.3F, no},
             {{node{1, 2, 4}, {1, 18, 4}}, 2.6F, 1.49F, 1.3F, unsaid_no},
             {{node{1, 2, 4}, {1, 18, 4}}, 2.6F, 1.51F, 1.3F, unsaid_yes},
             {{node{1, 2, 4}, {1, 18, 4}}, 3.6F, 0.0F, 1.3F, no},
         }},
        {"pier under a replaced deck",
         pier(true),
         {
             {{node{1, 2, 4}, {1, 18, 4}}, 2.6F, 1.4F, 1.3F, no},
             {{node{1, 2, 4}, {1, 18, 4}}, 2.6F, 1.6F, 1.3F, unsaid_yes},
         }},
        {"rim of a deck",
         rim(0.4),
         {
             {{node{1, 2, 4}, {1, 10, 4}}, 2.6F, 3.0F, 1.3F, unsaid_yes},
             {{node{1, 2, 4}, {1, 10, 4}}, 2.6F, 2.65F, 1.3F, unsaid_yes},
             {{node{1, 2, 4}, {1, 10, 4}}, 2.6F, 3.35F, 1.3F, unsaid_yes},
             {{node{0, 2, 6}, {0, 10, 6}}, 2.6F, 3.0F, 1.3F, no},
         }},
        {"rim of a deck, no step",
         rim(0.0),
         {
             {{node{1, 2, 4}, {1, 18, 4}}, 2.6F, 2.9995F, 1.3F, unsaid_yes},
             {{node{1, 2, 4}, {1, 18, 4}}, 2.6F, 2.998F, 1.3F, unsaid_no},
         }},
        {"behind a rail",
         behind_rail(3.0F, false),
         {
             {{node{1, 2, 4}, {1, 10, 4}}, 2.6F, 3.0F, 1.6F, no},
             {{node{1, 2, 4}, {1, 10, 4}}, 2.6F, 3.0F, 1.85F, no},
         }},
        {"other deck without a rail",
         behind_rail(3.0F, true),
         {
             {{node{1, 2, 4}, {1, 10, 4}}, 2.6F, 3.0F, 1.3F, no},
         }},
        {"behind a rail",
         behind_rail(3.3F, false),
         {
             {{node{1, 2, 4}, {1, 10, 4}}, 2.6F, 3.3F, 1.6F, no},
             {{node{1, 2, 4}, {1, 10, 4}}, 2.6F, 3.3F, 1.85F, no},
         }},
        {"other deck without a rail",
         behind_rail(3.3F, true),
         {
             {{node{1, 2, 4}, {1, 10, 4}}, 2.6F, 3.3F, 1.3F, no},
         }},
        {"behind a rail",
         behind_rail(3.39F, false),
         {
             {{node{1, 2, 4}, {1, 10, 4}}, 2.6F, 3.39F, 1.6F, no},
             {{node{1, 2, 4}, {1, 10, 4}}, 2.6F, 3.39F, 1.85F, no},
         }},
        {"other deck without a rail",
         behind_rail(3.39F, true),
         {
             {{node{1, 2, 4}, {1, 10, 4}}, 2.6F, 3.39F, 1.3F, no},
         }},
        {"behind a rail",
         behind_rail(2.65F, false),
         {
             {{node{1, 2, 4}, {1, 10, 4}}, 2.6F, 2.65F, 1.6F, no},
             {{node{1, 2, 4}, {1, 10, 4}}, 2.6F, 2.65F, 1.85F, no},
         }},
        {"other deck without a rail",
         behind_rail(2.65F, true),
         {
             {{node{1, 2, 4}, {1, 10, 4}}, 2.6F, 2.65F, 1.3F, no},
         }},
        {"slope around a hole, lying 0",
         all_ways[0].of(slope_around_hole()),
         {
             {{node{0, 1, 1}, {0, 4, 4}}, 1.51F, 4.7F, 1.52F, unsaid_yes},
             {{node{0, 1, 1}, {0, 4, 4}}, 1.51F, 3.3F, 1.52F, unsaid_yes},
             {{node{0, 1, 1}, {0, 4, 4}}, 1.51F, 5.2F, 1.52F, unsaid_no},
         }},
        {"slope around a hole, lying 1",
         all_ways[1].of(slope_around_hole()),
         {
             {{node{0, 10, 1}, {0, 7, 4}}, 1.49F, 4.7F, 1.52F, unsaid_yes},
             {{node{0, 10, 1}, {0, 7, 4}}, 1.49F, 3.3F, 1.52F, unsaid_yes},
             {{node{0, 10, 1}, {0, 7, 4}}, 1.49F, 5.2F, 1.52F, unsaid_no},
         }},
        {"slope around a hole, lying 2",
         all_ways[2].of(slope_around_hole()),
         {
             {{node{0, 1, 1}, {0, 4, 4}}, 1.52F, 4.7F, 1.51F, unsaid_yes},
             {{node{0, 1, 1}, {0, 4, 4}}, 1.52F, 3.3F, 1.51F, unsaid_yes},
             {{node{0, 1, 1}, {0, 4, 4}}, 1.52F, 5.2F, 1.51F, unsaid_no},
         }},
        {"slope around a hole, lying 3",
         all_ways[3].of(slope_around_hole()),
         {
             {{node{0, 10, 1}, {0, 7, 4}}, 1.48F, 4.7F, 1.51F, unsaid_yes},
             {{node{0, 10, 1}, {0, 7, 4}}, 1.48F, 3.3F, 1.51F, unsaid_yes},
             {{node{0, 10, 1}, {0, 7, 4}}, 1.48F, 5.2F, 1.51F, unsaid_no},
         }},
        {"end of a leg to another level",
         storeys(),
         {
             {{node{1, 10, 4}, {0, 10, 4}, true}, 2.6F, 0.0F, 1.1F, yes},
             {{node{1, 10, 4}, {0, 10, 4}, true}, 2.6F, 3.0F, 1.1F, no},
         }},
        {"in the air",
         storeys(),
         {
             {{node{0, 2, 4}, {0, 18, 4}}, 2.6F, 0.9F, 1.3F, yes},
             {{node{1, 2, 4}, {1, 18, 4}}, 2.6F, 0.9F, 1.3F, no},
             {{node{0, 2, 4}, {0, 18, 4}}, 2.6F, 1.5F, 1.3F, yes},
             {{node{1, 2, 4}, {1, 18, 4}}, 2.6F, 1.5F, 1.3F, no},
             {{node{0, 2, 4}, {0, 18, 4}}, 2.6F, 1.6F, 1.3F, no},
             {{node{1, 2, 4}, {1, 18, 4}}, 2.6F, 1.6F, 1.3F, yes},
             {{node{0, 2, 4}, {0, 18, 4}}, 2.6F, 9.0F, 1.3F, no},
             {{node{1, 2, 4}, {1, 18, 4}}, 2.6F, 9.0F, 1.3F, yes},
         }},
        {"two stands at one height",
         nearly_level(0.99999994F),
         {
             {{node{0, 2, 4}, {0, 10, 4}}, 2.625F, 1.25F, 1.125F, yes},
             {{node{1, 2, 4}, {1, 10, 4}}, 2.625F, 1.25F, 1.125F, yes},
         }},
        {"two stands nearly at one height",
         nearly_level(0.9999998F),
         {
             {{node{0, 2, 4}, {0, 10, 4}}, 2.625F, 1.25F, 1.125F, no},
             {{node{0, 2, 4}, {0, 10, 4}}, 2.625F, 1.2499998F, 1.125F, yes},
             {{node{1, 2, 4}, {1, 10, 4}}, 2.625F, 1.25F, 1.125F, yes},
             {{node{1, 2, 4}, {1, 10, 4}}, 2.625F, 1.2499998F, 1.125F, no},
         }},
        {"ways around a corner, open 0",
         one_way_open(0),
         {
             {{node{1, 1, 1}, {1, 4, 4}}, 1.625F, 3.0F, 1.625F, yes},
         }},
        {"ways around a corner, open 1",
         one_way_open(1),
         {
             {{node{1, 1, 1}, {1, 4, 4}}, 1.625F, 3.0F, 1.625F, yes},
         }},
        {"ways around a corner, open 2",
         one_way_open(2),
         {
             {{node{1, 1, 1}, {1, 4, 4}}, 1.625F, 3.0F, 1.625F, yes},
         }},
        {"ways around a corner, open 3",
         one_way_open(3),
         {
             {{node{1, 1, 1}, {1, 4, 4}}, 1.625F, 3.0F, 1.625F, no},
         }},
        {"pair of slopes without a stand 0.4 apart, body 0.4",
         sloping_pair({0.2, 0.4}, 0.4F),
         {
             {{node{0, 2, 4}, {0, 18, 4}}, 2.625F, 0.0F, 1.375F, unsaid_yes},
             {{node{1, 2, 4}, {1, 18, 4}}, 2.625F, 0.0F, 1.375F, unsaid_no},
         }},
        {"pair of slopes without a stand 0.44 apart, body 0.4",
         sloping_pair({0.2, 0.4}, 0.44F),
         {
             {{node{0, 2, 4}, {0, 18, 4}}, 2.625F, 0.0F, 1.375F, unsaid_yes},
             {{node{1, 2, 4}, {1, 18, 4}}, 2.625F, 0.0F, 1.375F, unsaid_no},
         }},
        {"pair of slopes without a stand 0.46 apart, body 0.4",
         sloping_pair({0.2, 0.4}, 0.46F),
         {
             {{node{0, 2, 4}, {0, 18, 4}}, 2.625F, 0.0F, 1.375F, unsaid_yes},
             {{node{1, 2, 4}, {1, 18, 4}}, 2.625F, 0.0F, 1.375F, unsaid_no},
         }},
        {"pair of slopes without a stand 0.5 apart, body 0.4",
         sloping_pair({0.2, 0.4}, 0.5F),
         {
             {{node{0, 2, 4}, {0, 18, 4}}, 2.625F, 0.0F, 1.375F, unsaid_yes},
             {{node{1, 2, 4}, {1, 18, 4}}, 2.625F, 0.0F, 1.375F, unsaid_no},
         }},
        {"pair of slopes without a stand 0.55 apart, body 0.4",
         sloping_pair({0.2, 0.4}, 0.55F),
         {
             {{node{0, 2, 4}, {0, 18, 4}}, 2.625F, 0.0F, 1.375F, unsaid_yes},
             {{node{1, 2, 4}, {1, 18, 4}}, 2.625F, 0.0F, 1.375F, unsaid_no},
         }},
        {"pair of slopes without a stand 0.6 apart, body 0.4",
         sloping_pair({0.2, 0.4}, 0.6F),
         {
             {{node{0, 2, 4}, {0, 18, 4}}, 2.625F, 0.0F, 1.375F, unsaid_yes},
             {{node{1, 2, 4}, {1, 18, 4}}, 2.625F, 0.0F, 1.375F, unsaid_no},
         }},
        {"pair of slopes without a stand 0.5 apart, body 0.5",
         sloping_pair({0.2, 0.5}, 0.5F),
         {
             {{node{0, 2, 4}, {0, 18, 4}}, 2.625F, 0.0F, 1.375F, unsaid_yes},
             {{node{1, 2, 4}, {1, 18, 4}}, 2.625F, 0.0F, 1.375F, unsaid_no},
         }},
        {"pair of slopes without a stand 0.55 apart, body 0.5",
         sloping_pair({0.2, 0.5}, 0.55F),
         {
             {{node{0, 2, 4}, {0, 18, 4}}, 2.625F, 0.0F, 1.375F, unsaid_yes},
             {{node{1, 2, 4}, {1, 18, 4}}, 2.625F, 0.0F, 1.375F, unsaid_no},
         }},
        {"pair of slopes without a stand 0.6 apart, body 0.5",
         sloping_pair({0.2, 0.5}, 0.6F),
         {
             {{node{0, 2, 4}, {0, 18, 4}}, 2.625F, 0.0F, 1.375F, unsaid_yes},
             {{node{1, 2, 4}, {1, 18, 4}}, 2.625F, 0.0F, 1.375F, unsaid_no},
         }},
        {"gentle ramp, body 0.4",
         ramp({0.2, 0.4}, 0.2F),
         {
             {{node{0, 2, 4}, {0, 18, 4}}, 2.505F, 1.904F, 1.125F, yes},
             {{node{0, 2, 4}, {0, 18, 4}}, 2.565F, 1.952F, 1.125F, yes},
             {{node{0, 2, 4}, {0, 18, 4}}, 2.615F, 1.992F, 1.125F, yes},
             {{node{0, 2, 4}, {0, 18, 4}}, 2.625F, 2.0F, 1.125F, yes},
             {{node{0, 2, 4}, {0, 18, 4}}, 2.635F, 2.008F, 1.125F, yes},
             {{node{0, 2, 4}, {0, 18, 4}}, 2.685F, 2.048F, 1.125F, yes},
             {{node{0, 2, 4}, {0, 18, 4}}, 2.745F, 2.096F, 1.125F, yes},
         }},
        {"gentle ramp, body 0.5",
         ramp({0.2, 0.5}, 0.2F),
         {
             {{node{0, 2, 4}, {0, 18, 4}}, 2.505F, 1.904F, 1.125F, yes},
             {{node{0, 2, 4}, {0, 18, 4}}, 2.565F, 1.952F, 1.125F, yes},
             {{node{0, 2, 4}, {0, 18, 4}}, 2.615F, 1.992F, 1.125F, yes},
             {{node{0, 2, 4}, {0, 18, 4}}, 2.625F, 2.0F, 1.125F, yes},
             {{node{0, 2, 4}, {0, 18, 4}}, 2.635F, 2.008F, 1.125F, yes},
             {{node{0, 2, 4}, {0, 18, 4}}, 2.685F, 2.048F, 1.125F, yes},
             {{node{0, 2, 4}, {0, 18, 4}}, 2.745F, 2.096F, 1.125F, yes},
         }},
        {"gentle ramp, body 1.8",
         ramp({0.2, 1.8}, 0.2F),
         {
             {{node{0, 2, 4}, {0, 18, 4}}, 2.505F, 1.904F, 1.125F, yes},
             {{node{0, 2, 4}, {0, 18, 4}}, 2.565F, 1.952F, 1.125F, yes},
             {{node{0, 2, 4}, {0, 18, 4}}, 2.615F, 1.992F, 1.125F, yes},
             {{node{0, 2, 4}, {0, 18, 4}}, 2.625F, 2.0F, 1.125F, yes},
             {{node{0, 2, 4}, {0, 18, 4}}, 2.635F, 2.008F, 1.125F, yes},
             {{node{0, 2, 4}, {0, 18, 4}}, 2.685F, 2.048F, 1.125F, yes},
             {{node{0, 2, 4}, {0, 18, 4}}, 2.745F, 2.096F, 1.125F, yes},
         }},
        {"steep ramp, body 0.4",
         ramp({0.06, 0.4}, 0.375F),
         {
             {{node{0, 2, 4}, {0, 18, 4}}, 2.51F, 3.375F, 1.125F, yes},
             {{node{0, 2, 4}, {0, 18, 4}}, 2.51F, 3.475F, 1.125F, yes},
             {{node{0, 2, 4}, {0, 18, 4}}, 2.51F, 3.505F, 1.125F, yes},
             {{node{0, 2, 4}, {0, 18, 4}}, 2.51F, 3.575F, 1.125F, yes},
             {{node{0, 2, 4}, {0, 18, 4}}, 2.51F, 3.75F, 1.125F, yes},
         }},
        {"steep ramp, body 0.5",
         ramp({0.2, 0.5}, 0.375F),
         {
             {{node{0, 2, 4}, {0, 18, 4}}, 2.51F, 3.375F, 1.125F, yes},
             {{node{0, 2, 4}, {0, 18, 4}}, 2.51F, 3.475F, 1.125F, yes},
             {{node{0, 2, 4}, {0, 18, 4}}, 2.51F, 3.505F, 1.125F, yes},
             {{node{0, 2, 4}, {0, 18, 4}}, 2.51F, 3.575F, 1.125F, yes},
             {{node{0, 2, 4}, {0, 18, 4}}, 2.51F, 3.75F, 1.125F, yes},
         }},
        {"steep ramp, body 1.8",
         ramp({0.06, 1.8}, 0.375F),
         {
             {{node{0, 2, 4}, {0, 18, 4}}, 2.51F, 3.375F, 1.125F, yes},
             {{node{0, 2, 4}, {0, 18, 4}}, 2.51F, 3.475F, 1.125F, yes},
             {{node{0, 2, 4}, {0, 18, 4}}, 2.51F, 3.505F, 1.125F, yes},
             {{node{0, 2, 4}, {0, 18, 4}}, 2.51F, 3.575F, 1.125F, yes},
             {{node{0, 2, 4}, {0, 18, 4}}, 2.51F, 3.75F, 1.125F, yes},
         }},
        {"platform, body 0.4",
         platform({0.15, 0.4}),
         {
             {{node{0, 9, 9}, {0, 13, 9}}, 3.375F, 0.375F, 2.375F, yes},
             {{node{0, 9, 9}, {0, 13, 9}}, 3.435F, 0.21660013F, 2.435F, yes},
             {{node{0, 9, 9}, {0, 13, 9}}, 3.465F, 0.15360017F, 2.465F, yes},
             {{node{0, 9, 9}, {0, 13, 9}}, 3.495F, 0.10140018F, 2.495F, yes},
         }},
        {"platform, body 1.8",
         platform({0.25, 1.8}),
         {
             {{node{0, 9, 9}, {0, 13, 9}}, 3.375F, 0.375F, 2.375F, yes},
             {{node{0, 9, 9}, {0, 13, 9}}, 3.435F, 0.21660013F, 2.435F, yes},
             {{node{0, 9, 9}, {0, 13, 9}}, 3.465F, 0.15360017F, 2.465F, yes},
             {{node{0, 9, 9}, {0, 13, 9}}, 3.495F, 0.10140018F, 2.495F, yes},
         }},
        {"platform, body 0.5",
         platform({0.2, 0.5}),
         {
             {{node{0, 9, 9}, {0, 13, 9}}, 3.375F, 0.375F, 2.375F, yes},
             {{node{0, 9, 9}, {0, 13, 9}}, 3.435F, 0.21660013F, 2.435F, yes},
             {{node{0, 9, 9}, {0, 13, 9}}, 3.465F, 0.15360017F, 2.465F, yes},
             {{node{0, 9, 9}, {0, 13, 9}}, 3.495F, 0.10140018F, 2.495F, yes},
         }},
        {"pair of slopes 0.36 apart, body 0.35",
         two_slopes({0.15, 0.35, 0.3}, 0.36F),
         {
             {{node{0, 4, 8}, {0, 8, 8}}, 2.005F, 2.8576F, 2.005F, yes},
             {{node{1, 4, 8}, {1, 8, 8}}, 2.005F, 2.8576F, 2.005F, no},
             {{node{0, 4, 8}, {0, 8, 8}}, 2.005F, 3.2176F, 2.005F, no},
             {{node{1, 4, 8}, {1, 8, 8}}, 2.005F, 3.2176F, 2.005F, yes},
             {{node{0, 4, 8}, {0, 8, 8}}, 2.065F, 2.9488F, 2.065F, yes},
             {{node{1, 4, 8}, {1, 8, 8}}, 2.065F, 2.9488F, 2.065F, no},
             {{node{0, 4, 8}, {0, 8, 8}}, 2.065F, 3.3088002F, 2.065F, no},
             {{node{1, 4, 8}, {1, 8, 8}}, 2.065F, 3.3088002F, 2.065F, yes},
             {{node{0, 4, 8}, {0, 8, 8}}, 2.125F, 3.04F, 2.125F, yes},
             {{node{1, 4, 8}, {1, 8, 8}}, 2.125F, 3.04F, 2.125F, no},
             {{node{0, 4, 8}, {0, 8, 8}}, 2.125F, 3.4F, 2.125F, no},
             {{node{1, 4, 8}, {1, 8, 8}}, 2.125F, 3.4F, 2.125F, yes},
             {{node{0, 4, 8}, {0, 8, 8}}, 2.185F, 3.1311998F, 2.185F, yes},
             {{node{1, 4, 8}, {1, 8, 8}}, 2.185F, 3.1311998F, 2.185F, no},
             {{node{0, 4, 8}, {0, 8, 8}}, 2.185F, 3.4912F, 2.185F, no},
             {{node{1, 4, 8}, {1, 8, 8}}, 2.185F, 3.4912F, 2.185F, yes},
             {{node{0, 4, 8}, {0, 8, 8}}, 2.245F, 3.2224F, 2.245F, yes},
             {{node{1, 4, 8}, {1, 8, 8}}, 2.245F, 3.2224F, 2.245F, no},
             {{node{0, 4, 8}, {0, 8, 8}}, 2.245F, 3.5824F, 2.245F, no},
             {{node{1, 4, 8}, {1, 8, 8}}, 2.245F, 3.5824F, 2.245F, yes},
         }},
        {"pair of slopes 0.41 apart, body 0.4",
         two_slopes({0.15, 0.4}, 0.41F),
         {
             {{node{0, 4, 8}, {0, 8, 8}}, 2.005F, 2.8576F, 2.005F, yes},
             {{node{1, 4, 8}, {1, 8, 8}}, 2.005F, 2.8576F, 2.005F, no},
             {{node{0, 4, 8}, {0, 8, 8}}, 2.005F, 3.2676F, 2.005F, no},
             {{node{1, 4, 8}, {1, 8, 8}}, 2.005F, 3.2676F, 2.005F, yes},
             {{node{0, 4, 8}, {0, 8, 8}}, 2.065F, 2.9488F, 2.065F, yes},
             {{node{1, 4, 8}, {1, 8, 8}}, 2.065F, 2.9488F, 2.065F, no},
             {{node{0, 4, 8}, {0, 8, 8}}, 2.065F, 3.3588002F, 2.065F, no},
             {{node{1, 4, 8}, {1, 8, 8}}, 2.065F, 3.3588002F, 2.065F, yes},
             {{node{0, 4, 8}, {0, 8, 8}}, 2.125F, 3.04F, 2.125F, yes},
             {{node{1, 4, 8}, {1, 8, 8}}, 2.125F, 3.04F, 2.125F, no},
             {{node{0, 4, 8}, {0, 8, 8}}, 2.125F, 3.45F, 2.125F, no},
             {{node{1, 4, 8}, {1, 8, 8}}, 2.125F, 3.45F, 2.125F, yes},
             {{node{0, 4, 8}, {0, 8, 8}}, 2.185F, 3.1311998F, 2.185F, yes},
             {{node{1, 4, 8}, {1, 8, 8}}, 2.185F, 3.1311998F, 2.185F, no},
             {{node{0, 4, 8}, {0, 8, 8}}, 2.185F, 3.5412F, 2.185F, no},
             {{node{1, 4, 8}, {1, 8, 8}}, 2.185F, 3.5412F, 2.185F, yes},
             {{node{0, 4, 8}, {0, 8, 8}}, 2.245F, 3.2224F, 2.245F, yes},
             {{node{1, 4, 8}, {1, 8, 8}}, 2.245F, 3.2224F, 2.245F, no},
             {{node{0, 4, 8}, {0, 8, 8}}, 2.245F, 3.6324F, 2.245F, no},
             {{node{1, 4, 8}, {1, 8, 8}}, 2.245F, 3.6324F, 2.245F, yes},
         }},
        {"pair of slopes 0.51 apart, body 0.5",
         two_slopes({0.2, 0.5}, 0.51F),
         {
             {{node{0, 4, 8}, {0, 8, 8}}, 2.005F, 2.8576F, 2.005F, yes},
             {{node{1, 4, 8}, {1, 8, 8}}, 2.005F, 2.8576F, 2.005F, no},
             {{node{0, 4, 8}, {0, 8, 8}}, 2.005F, 3.3676F, 2.005F, no},
             {{node{1, 4, 8}, {1, 8, 8}}, 2.005F, 3.3676F, 2.005F, yes},
             {{node{0, 4, 8}, {0, 8, 8}}, 2.065F, 2.9488F, 2.065F, yes},
             {{node{1, 4, 8}, {1, 8, 8}}, 2.065F, 2.9488F, 2.065F, no},
             {{node{0, 4, 8}, {0, 8, 8}}, 2.065F, 3.4588F, 2.065F, no},
             {{node{1, 4, 8}, {1, 8, 8}}, 2.065F, 3.4588F, 2.065F, yes},
             {{node{0, 4, 8}, {0, 8, 8}}, 2.125F, 3.04F, 2.125F, yes},
             {{node{1, 4, 8}, {1, 8, 8}}, 2.125F, 3.04F, 2.125F, no},
             {{node{0, 4, 8}, {0, 8, 8}}, 2.125F, 3.55F, 2.125F, no},
             {{node{1, 4, 8}, {1, 8, 8}}, 2.125F, 3.55F, 2.125F, yes},
             {{node{0, 4, 8}, {0, 8, 8}}, 2.185F, 3.1311998F, 2.185F, yes},
             {{node{1, 4, 8}, {1, 8, 8}}, 2.185F, 3.1311998F, 2.185F, no},
             {{node{0, 4, 8}, {0, 8, 8}}, 2.185F, 3.6411998F, 2.185F, no},
             {{node{1, 4, 8}, {1, 8, 8}}, 2.185F, 3.6411998F, 2.185F, yes},
             {{node{0, 4, 8}, {0, 8, 8}}, 2.245F, 3.2224F, 2.245F, yes},
             {{node{1, 4, 8}, {1, 8, 8}}, 2.245F, 3.2224F, 2.245F, no},
             {{node{0, 4, 8}, {0, 8, 8}}, 2.245F, 3.7324F, 2.245F, no},
             {{node{1, 4, 8}, {1, 8, 8}}, 2.245F, 3.7324F, 2.245F, yes},
         }},
        {"sloping deck",
         sloping_deck(),
         {
             {{node{0, 10, 2}, {0, 10, 4}}, 2.74F, 0.12F, 1.375F, unsaid_yes},
             {{node{0, 10, 2}, {0, 10, 4}}, 2.74F, 0.120063F, 1.375F, unsaid_yes},
             {{node{1, 10, 2}, {1, 10, 4}}, 2.74F, 0.12F, 1.375F, no},
             {{node{1, 10, 2}, {1, 10, 4}}, 2.74F, 0.120063F, 1.375F, no},
         }},
        {"low deck, body 0.4",
         low_deck({0.2, 0.4}, true),
         {
             {{node{1, 2, 4}, {1, 10, 4}}, 2.625F, 0.0F, 1.375F, no},
             {{node{1, 2, 4}, {1, 10, 4}}, 2.625F, 0.001F, 1.375F, no},
         }},
        {"low deck over nothing, body 0.4",
         low_deck({0.2, 0.4}, false),
         {
             {{node{1, 2, 4}, {1, 10, 4}}, 2.625F, 0.0F, 1.375F, no},
         }},
        {"low deck, body 0.5",
         low_deck({0.2, 0.5}, true),
         {
             {{node{1, 2, 4}, {1, 10, 4}}, 2.625F, 0.0F, 1.375F, no},
             {{node{1, 2, 4}, {1, 10, 4}}, 2.625F, 0.001F, 1.375F, no},
         }},
        {"low deck over nothing, body 0.5",
         low_deck({0.2, 0.5}, false),
         {
             {{node{1, 2, 4}, {1, 10, 4}}, 2.625F, 0.0F, 1.375F, no},
         }},
        {"low corner, one way open",
         low_corner({0.2, 0.4}, 0),
         {
             {{node{1, 1, 1}, {1, 4, 4}}, 1.625F, 0.0F, 1.375F, unsaid_no},
             {{node{1, 4, 4}, {1, 1, 1}}, 1.625F, 0.0F, 1.375F, unsaid_no},
             {{node{1, 1, 1}, {1, 4, 4}}, 1.625F, 0.45F, 1.375F, unsaid_yes},
             {{node{1, 4, 4}, {1, 1, 1}}, 1.625F, 0.45F, 1.375F, unsaid_yes},
         }},
        {"low corner, no way open",
         low_corner({0.2, 0.4}, 1),
         {
             {{node{1, 1, 1}, {1, 4, 4}}, 1.625F, 0.0F, 1.375F, unsaid_no},
             {{node{1, 4, 4}, {1, 1, 1}}, 1.625F, 0.0F, 1.375F, unsaid_no},
             {{node{1, 1, 1}, {1, 4, 4}}, 1.625F, 0.45F, 1.375F, unsaid_no},
             {{node{1, 4, 4}, {1, 1, 1}}, 1.625F, 0.45F, 1.375F, unsaid_no},
         }},
        {"low corner, one way open",
         low_corner({0.2, 0.5}, 0),
         {
             {{node{1, 1, 1}, {1, 4, 4}}, 1.625F, 0.0F, 1.375F, unsaid_no},
             {{node{1, 4, 4}, {1, 1, 1}}, 1.625F, 0.0F, 1.375F, unsaid_no},
             {{node{1, 1, 1}, {1, 4, 4}}, 1.625F, 0.55F, 1.375F, unsaid_yes},
             {{node{1, 4, 4}, {1, 1, 1}}, 1.625F, 0.55F, 1.375F, unsaid_yes},
         }},
        {"low corner, no way open",
         low_corner({0.2, 0.5}, 1),
         {
             {{node{1, 1, 1}, {1, 4, 4}}, 1.625F, 0.0F, 1.375F, unsaid_no},
             {{node{1, 4, 4}, {1, 1, 1}}, 1.625F, 0.0F, 1.375F, unsaid_no},
             {{node{1, 1, 1}, {1, 4, 4}}, 1.625F, 0.55F, 1.375F, unsaid_no},
             {{node{1, 4, 4}, {1, 1, 1}}, 1.625F, 0.55F, 1.375F, unsaid_no},
         }},
        {"spiral of steps, body 0.4",
         spiral_of_steps({0.2, 0.4}),
         {
             {{node{0, 17, 1}, {0, 16, 1}}, 4.125F, 1.1999999F, 0.375F, yes},
             {{node{0, 17, 1}, {0, 16, 1}}, 4.125F, 1.1999999F, 0.495F, yes},
             {{node{0, 17, 1}, {0, 16, 1}}, 4.245F, 1.0128001F, 0.375F, yes},
             {{node{0, 17, 1}, {0, 16, 1}}, 4.245F, 0.65337646F, 0.495F, yes},
         }},
        {"spiral of steps, body 0.5",
         spiral_of_steps({0.2, 0.5}),
         {
             {{node{0, 17, 1}, {0, 16, 1}}, 4.125F, 1.1999999F, 0.375F, yes},
             {{node{0, 17, 1}, {0, 16, 1}}, 4.125F, 1.1999999F, 0.495F, yes},
             {{node{0, 17, 1}, {0, 16, 1}}, 4.245F, 1.0128001F, 0.375F, yes},
             {{node{0, 17, 1}, {0, 16, 1}}, 4.245F, 0.65337646F, 0.495F, yes},
         }},
        {"spiral of steps, body 1.8",
         spiral_of_steps({0.2, 1.8}),
         {
             {{node{0, 17, 1}, {0, 16, 1}}, 4.125F, 1.1999999F, 0.375F, yes},
             {{node{0, 17, 1}, {0, 16, 1}}, 4.125F, 1.1999999F, 0.495F, yes},
             {{node{0, 17, 1}, {0, 16, 1}}, 4.245F, 1.0128001F, 0.375F, yes},
             {{node{0, 17, 1}, {0, 16, 1}}, 4.245F, 0.65337646F, 0.495F, yes},
         }},
        {"behind a hole",
         holed_deck(),
         {
             {{node{1, 2, 4}, {1, 18, 4}}, 2.63F, 3.0F, 1.6F, no},
             {{node{1, 2, 4}, {1, 18, 4}}, 2.9F, 3.0F, 1.6F, yes},
         }},
        {"beside a wall",
         beside_wall(),
         {
             {{node{1, 2, 4}, {1, 18, 4}}, 2.6F, 0.0F, 1.3F, unsaid_no},
             {{node{1, 2, 4}, {1, 18, 4}}, 2.6F, 1.5F, 1.3F, unsaid_no},
             {{node{1, 2, 4}, {1, 18, 4}}, 2.6F, 3.0F, 1.3F, unsaid_yes},
             {{node{1, 2, 4}, {1, 18, 4}}, 2.6F, 3.39F, 1.3F, unsaid_yes},
             {{node{1, 2, 4}, {1, 18, 4}}, 2.6F, 3.41F, 1.3F, unsaid_no},
         }},
        {"stair to another level",
         footbridge(),
         {
             {{node{0, 1, 4}, {1, 2, 4}, true}, 0.45F, 0.0F, 1.125F, no},
             {{node{1, 2, 4}, {0, 1, 4}, true}, 0.45F, 0.0F, 1.125F, yes},
             {{node{0, 1, 4}, {1, 2, 4}, true}, 0.55F, 0.375F, 1.125F, yes},
             {{node{1, 2, 4}, {0, 1, 4}, true}, 0.55F, 0.375F, 1.125F, no},
         }},
        {"ledge over the ground",
         ledge_over_ground(),
         {
             {{node{0, 2, 4}, {0, 18, 4}}, 2.625F, 4.0F, 1.375F, no},
         }},
        {"around the corner of a wall",
         slope_with_corner(),
         {
             {{node{0, 2, 4}, {0, 10, 4}}, 3.2F, 3.0F, 1.7F, yes},
             {{node{0, 2, 4}, {0, 10, 4}}, 2.8F, 2.75F, 1.6F, unsaid_yes},
         }},
        {"end of a slope 0.4 high",
         end_of_slope(0.4F),
         {
             {{node{1, 2, 4}, {1, 18, 4}}, 2.6F, 0.1F, 1.3F, yes},
         }},
        {"end of a slope 1.5 high",
         end_of_slope(1.5F),
         {
             {{node{1, 2, 4}, {1, 18, 4}}, 2.6F, 1.1F, 1.3F, yes},
         }},
        {"end of a slope 3 high",
         end_of_slope(3.0F),
         {
             {{node{1, 2, 4}, {1, 18, 4}}, 2.6F, 2.6F, 1.3F, yes},
         }},
        {"over the edge of a deck",
         over_edge(),
         {
             {{node{1, 2, 4}, {1, 18, 4}}, 2.6F, 3.0F, 1.3F, unsaid_yes},
             {{node{1, 2, 4}, {1, 18, 4}}, 2.6F, 2.5F, 1.3F, unsaid_no},
             {{node{1, 2, 4}, {1, 18, 4}}, 2.6F, 0.41F, 1.3F, unsaid_no},
             {{node{1, 2, 4}, {1, 18, 4}}, 2.625F, 0.4F, 1.375F, no},
             {{node{1, 2, 4}, {1, 18, 4}}, 2.6F, 0.39F, 1.3F, no},
             {{node{1, 2, 4}, {1, 18, 4}}, 2.6F, 0.0F, 1.3F, no},
             // It hangs on the rim, over the column where a search from there starts.
             {{node{0, 2, 5}, {0, 10, 5}}, 2.625F, 2.993F, 1.3F, yes},
         }},
        {"low room",
         low_room({0.25F, 0.45F}),
         {
             {{node{0, 2, 4}, {0, 10, 4}}, 2.74F, 0.21F, 1.125F, yes},
             {{node{1, 2, 4}, {1, 10, 4}}, 2.74F, 0.21F, 1.125F, no},
         }},
        {"floor over ground that leaves no room",
         beside_closed_ground(0.65F),
         {
             {{node{0, 2, 4}, {0, 18, 4}}, 2.6F, 0.65F, 1.1F, yes},
             {{node{0, 2, 4}, {0, 18, 4}}, 2.6F, 0.651F, 1.1F, yes},
             {{node{0, 2, 4}, {0, 18, 4}}, 2.74F, 0.6F, 1.24F, yes},
             {{node{0, 2, 4}, {0, 18, 4}}, 2.74F, 0.75F, 1.24F, yes},
         }},
        {"floor right under captured ground",
         beside_closed_ground(-0.125F),
         {
             {{node{0, 2, 4}, {0, 18, 4}}, 2.625F, -0.124F, 1.125F, yes},
             {{node{0, 2, 4}, {0, 18, 4}}, 2.74F, -0.115F, 1.24F, yes},
         }},
        {"just half a body over the ground, where the millimetre of room decides",
         beside_closed_ground(0.5F, {0.1, 0.4}),
         {
             {{node{0, 2, 4}, {0, 18, 4}}, 2.625F, 0.301F, 1.125F, yes},
             {{node{0, 2, 4}, {0, 18, 4}}, 2.625F, 0.30025F, 1.125F, unsaid_yes},
         }},
        {"slope over ground that leaves no room",
         slope_over_closed_ground(),
         {
             {{node{0, 2, 4}, {0, 18, 4}}, 2.675F, 9.656F, 1.125F, yes},
             {{node{0, 2, 4}, {0, 18, 4}}, 2.575F, 9.816F, 1.125F, yes},
         }},
        {"low room, where the ground has a hollow that the bake does not know",
         low_room({0.5F, 0.53F}),
         {
             {{node{0, 2, 4}, {0, 10, 4}}, 5.0F, 0.248F, 2.0F, yes},
             {{node{1, 2, 4}, {1, 10, 4}}, 5.0F, 0.248F, 2.0F, no},
         }},
        {"on a rail between two decks",
         behind_rail(3.3F, false),
         {
             {{node{1, 2, 4}, {1, 18, 4}}, 2.6F, 3.0F, 1.3F, unsaid_yes},
             {{node{1, 2, 4}, {1, 18, 4}}, 2.6F, 0.0F, 1.6F, no},
         }},
        {"strip beside the ground",
         strip_beside_ground(),
         {
             {{node{1, 2, 4}, {1, 18, 4}}, 2.6F, 0.3F, 1.1F, yes},
             {{node{1, 2, 4}, {1, 18, 4}}, 2.6F, 0.2F, 1.3F, no},
             {{node{1, 2, 4}, {1, 18, 4}}, 2.6F, 0.0F, 1.3F, no},
             {{node{1, 2, 4}, {1, 18, 4}}, 2.6F, 0.0F, 1.6F, unsaid_no},
             {{node{1, 2, 4}, {1, 18, 4}}, 2.6F, 0.0F, 1.8F, no},
         }},
        {"crossed slopes, large cells",
         crossed_slopes({0.5F, 0.0351861F, 0.21875F, 0.625F}),
         {
             {{node{1, 2, 4}, {1, 10, 4}}, 5.625F, 2.863311F, 2.625F, unsaid_no},
         }},
        {"crossed slopes of 44.71 degrees",
         crossed_slopes({0.25F, 0.08142494F, 0.175F, 0.67F}),
         {
             {{node{1, 2, 4}, {1, 10, 4}}, 3.0464287F, 1.9214249F, 1.5464286F, no},
         }},
        {"many floors under the feet",
         many_floors_below(),
         {
             {{node{1, 2, 4}, {1, 18, 4}}, 2.625F, 0.0F, 1.375F, unsaid_no},
         }},
        {"deck that splits",
         splitting_deck(),
         {
             {{node{1, 2, 4}, {1, 18, 4}}, 2.625F, 2.75F, 1.375F, unsaid_yes},
             {{node{1, 2, 4}, {1, 18, 4}}, 2.625F, 3.25F, 1.375F, unsaid_yes},
             {{node{1, 2, 4}, {1, 18, 4}}, 2.625F, 2.75F, 1.625F, unsaid_yes},
         }},
    };
}

/// The same map without any ground in some blocks of the world.
level_map without_ground(level_map map, nav_test::nav::direction first, std::span<const khaoz_nav_block_place> gone) {
    const auto in_gone = [&](int x, int z) {
        const auto place = nav_test::nav::block_of(first.x + x, first.z + z);
        return std::ranges::any_of(gone, [&](const auto& block) { return block.x == place.x && block.z == place.z; });
    };
    for (int z = 0; z < map.height; ++z)
        for (int x = 0; x < map.width; ++x)
            if (in_gone(x, z)) {
                for (auto& level : map.levels)
                    level[map.index(x, z)] = gap;
                map.closed.erase({x, z});
                map.replaced.erase({x, z});
            }
    std::erase_if(map.links, [&](const khaoz_nav_link& link) {
        return in_gone(link.from_x, link.from_z) || in_gone(link.to_x, link.to_z);
    });
    return map;
}

/// Compares each row, while some blocks are missing, with a world that has no ground there, and counts the rows that
/// lack a block. The map lies over a corner of four blocks, and of the twelve ways to lack one to three of them each
/// turn takes two others.
std::size_t closed_like_no_ground(const case_field& field, nav_test::nav::direction first, std::size_t turn) {
    CAPTURE(field.name);
    const nav_test::level_world whole(field.map, first);
    std::vector<khaoz_nav_leg_body> bodies;
    for (const auto& row : field.rows)
        for (const uint8_t close_missing : {uint8_t{0}, uint8_t{1}}) {
            bodies.push_back(whole.body(row.leg, whole.at(row.x, row.y, row.z)));
            bodies.back().close_missing = close_missing;
        }
    const auto ask = [&](const nav_test::world_token& world) {
        std::vector<khaoz_nav_world_verdict> said(bodies.size());
        REQUIRE(khaoz_nav_world_check_levels(world.value(), bodies.data(), static_cast<uint32_t>(bodies.size()),
                                             said.data()) == KHAOZ_OK);
        return said;
    };
    std::size_t lacking = 0;
    for (const std::size_t way : {turn % 12, (turn + 5) % 12}) {
        CAPTURE(way);
        std::vector<khaoz_nav_block_place> gone{{0, 0}, {1, 0}, {0, 1}, {1, 1}};
        std::ranges::rotate(gone, gone.begin() + static_cast<std::ptrdiff_t>(way % 4));
        gone.resize(1 + way % 3);
        const nav_test::world_token world(whole.loaded().pieces);
        nav_test::take_out(world.value(), gone);
        const nav_test::held_map bare(without_ground(field.map, first, gone), first);
        const auto said = ask(world);
        const auto right = ask(nav_test::world_token(nav_test::cut_and_read(bare.whole)));
        for (std::size_t i = 0; i < bodies.size(); i += 2) {
            CAPTURE(bodies[i].feet.x);
            CAPTURE(bodies[i].feet.y);
            CAPTURE(bodies[i].feet.z);
            lacking += static_cast<std::size_t>(said[i].verdict == nav_test::lacks);
            CHECK(said[i + 1].verdict == right[i].verdict);
            CHECK(said[i + 1].need.present == 0);
        }
    }
    return lacking;
}

} // namespace

TEST_SUITE("nav_world_levels") {

    TEST_CASE(
        "the height at which a body rests decides on a stand of its level, and without one the answer is not yes") {
        const auto fields = height_cases();
        std::size_t asked = 0, on_the_level = 0;
        // Each field lies once within a block or over one border, and once over a corner of blocks or of squares.
        for (std::size_t i = 0; i < 2 * fields.size(); ++i) {
            const auto& field = fields[i / 2];
            const auto first = nav_test::places.at(2 * (i % 2) + i / 2 % 2);
            CAPTURE(first.x);
            CAPTURE(field.name);
            const nav_test::level_world world(field.map, first);
            for (const auto& row : field.rows) {
                CAPTURE(row.leg.to.layer);
                CAPTURE(row.leg.to.x);
                CAPTURE(row.x);
                CAPTURE(row.y);
                CAPTURE(row.z);
                ++asked;
                on_the_level += static_cast<std::size_t>(row.right == unsaid_yes);
                CHECK(world.ask(row.leg, world.at(row.x, row.y, row.z)).verdict ==
                      ((row.right & unsaid) != 0 ? nav_test::unsure : row.right));
            }
        }
        CHECK(asked == 2 * 272);
        // So many bodies are on their level and walk on towards the waypoint, which lies on a stand.
        CHECK(on_the_level == 2 * 39);
    }

    TEST_CASE("with missing blocks closed a body hears what it hears in a world that has no ground there") {
        std::size_t lacking = 0, turn = 0;
        for (const auto& field : height_cases())
            lacking += closed_like_no_ground(field, nav_test::places[2], turn++);
        CHECK(lacking > 50);
    }
}
