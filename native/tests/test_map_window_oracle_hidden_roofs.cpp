#include "map_window_oracle.hpp"
#include "map_window_oracle_fixture.hpp"
#include "map_window_oracle_windows.hpp"
#include "worlddata/map/scene_acquisition.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <memory>
#include <ostream>
#include <span>
#include <string_view>

namespace {

using namespace map_window_oracle;

/// Two halls and their roof, each in a window of its own.
struct roof_map {
    explicit roof_map(const char* file) : map(open_file(file)), source(capture_fixture(*map, "placement-union")) {}

    comparison compare(const scene_scope& scope) const {
        return compare_window(*map, source, {"hidden-roof", 0, scope}, {.narrow = narrow_scene, .whole = whole_scene});
    }

    bool holds(const scene_scope& scope, std::string_view roof) const {
        const auto answer = narrow_scene(*map, source, scope);
        REQUIRE(answer.scene);
        const auto& placements = answer.scene->product().seating().placements;
        return std::ranges::find(placements, roof, &effective_resolved_placement::id) != placements.end();
    }

    std::shared_ptr<const open_map> map;
    std::shared_ptr<const scene_generation> source;
};

struct room_window {
    float x, z, side;
};

constexpr auto without_objects = static_cast<scene_channels>(static_cast<unsigned>(scene_channels::terrain) |
                                                             static_cast<unsigned>(scene_channels::annotations) |
                                                             static_cast<unsigned>(scene_channels::rooms));

constexpr const char* one_hall = "fixtures/map/placement-cell-roof-later.json";
constexpr const char* two_halls = "fixtures/map/placement-cell-roof-linked.json";

scene_scope around_roof(float x, float reach) { return scope_for(x - reach, .5F - reach, x + reach, .5F + reach); }

void check_rooms_alone(const roof_map& map, std::string_view roof, std::span<const room_window> windows) {
    for (const auto& window : windows)
        for (const auto channels : {scene_channels::all, without_objects}) {
            const auto scope = scope_for(window.x, window.z, window.x + window.side, window.z + window.side, channels);
            CAPTURE(window.x);
            CAPTURE(window.side);
            check_fully_equal(map.compare(scope));
            CHECK_FALSE(map.holds(scope, roof));
        }
}

void check_roof_window(const roof_map& map, std::string_view roof, const scene_scope& scope, compared_kind kind) {
    CHECK(map.holds(scope, roof));
    const auto answer = map.compare(scope);
    check_fully_equal(answer);
    CHECK(answer.compared[kind] > 0);
    CHECK(answer.compared[compared_kind::drawn_roof_cells] > 0);
    CHECK(answer.undrawn_roof_cells == "");
}

} // namespace

TEST_CASE("the window beside a hall hides the hall's roof as the whole map does" *
          doctest::test_suite("map_window_oracle_hidden_roofs")) {
    constexpr std::array beside_door{room_window{895.5F, -.5F, 1}, room_window{893, -3, 6}, room_window{884, -12, 24},
                                     room_window{864, -32, 64}};
    const roof_map door(one_hall);
    check_rooms_alone(door, "door", beside_door);
    check_roof_window(door, "door", around_roof(1010, .5F), compared_kind::roofs_hidden_from_beside);
    check_roof_window(door, "door", around_roof(1010, 130), compared_kind::hidden_roofs);

    constexpr std::array beside_leaf{room_window{895.5F, -.5F, 1},  room_window{893, -3, 6},
                                     room_window{1087.5F, -.5F, 1}, room_window{1085, -3, 6},
                                     room_window{1076, -12, 24},    room_window{1056, -32, 64}};
    const roof_map leaf(two_halls);
    check_rooms_alone(leaf, "leaf", beside_leaf);
    check_roof_window(leaf, "leaf", around_roof(900, .5F), compared_kind::roofs_hidden_from_beside);
    check_roof_window(leaf, "leaf", around_roof(900, 130), compared_kind::hidden_roofs);
}

TEST_CASE("a roof hides for somebody in its room in the next window (#2637)" *
          doctest::test_suite("map_window_oracle_roofs_from_beside")) {
    CHECK(roof_map(one_hall).compare(around_roof(1010, .5F)).visible_roofs == "");
    CHECK(roof_map(two_halls).compare(around_roof(900, .5F)).visible_roofs == "");
    CHECK(roof_map(two_halls).compare(around_roof(900, 130)).visible_roofs == "");
}
