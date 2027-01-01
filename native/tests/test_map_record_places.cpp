#include "common/fp_scope.hpp"
#include "worlddata/map/effective_source_geometry.hpp"

#include <doctest/doctest.h>

#include <array>
#include <optional>
#include <string_view>

using namespace khaoz::worlddata::map;

namespace {

/// Two floors with poses of their own. Each carries one line of a wall, and the lower one has an opening.
struct posed_wall {
    effective_surface low{{"low", imported_metre_centimetre}, {}, space_pose{5, 0, 2, 0, 2}};
    effective_surface high{{"high", imported_metre_centimetre}, {}, space_pose{11, 0, 4, 0, 1}};
    std::array<chain_vertex, 2> low_points{{{{"low", {0, 0, 1}}, 0}, {{"low", {1, 0, 1}}, 0}}};
    std::array<chain_vertex, 2> high_points{{{{"high", {0, 0, 1}}, 100}, {{"high", {1, 0, 1}}, 100}}};
    std::array<std::int32_t, 1> cells{0};
    record_ref low_line{"low-line", {"low", 0, 0}}, high_line{"high-line", {"high", 0, 0}},
        hatch{"hatch", {"low", 0, 0}};
    std::array<topology_record, 3> here{{{"low-line", boundary_chain{chain_kind::authored, {}, low_points}},
                                         {"high-line", boundary_chain{chain_kind::authored, {}, high_points}},
                                         {"hatch", horizontal_opening{{"low", 0, 0}, cells}}}};
    std::string_view absent{}, unread{};

    [[nodiscard]] record_places places() const {
        return {[this](std::string_view id) -> const effective_surface& { return id == "low" ? low : high; },
                [this](const record_ref& reference) -> const topology_record* {
                    for (const auto& record : here)
                        if (record.id == reference.id && record.id != absent && reference.anchor.surface_id != unread)
                            return &record;
                    return nullptr;
                },
                [](std::string_view) { return std::optional<space_pose>{}; },
                [this](patch_key_view key) { return key.surface_id != unread; }};
    }
    [[nodiscard]] static topology_record wall(record_ref lower, record_ref upper) {
        return {"wall", wall_strip{lower, upper, strip_facing::two_sided, 1}};
    }
};

void check_box(const std::optional<membership_rect>& found, int min_x, int min_z, int max_x, int max_z) {
    REQUIRE(found.has_value());
    const auto box = found.value_or(membership_rect{});
    CHECK(box.minimum.x.floor() == min_x);
    CHECK(box.minimum.z.floor() == min_z);
    CHECK(box.maximum.x.floor() == max_x);
    CHECK(box.maximum.z.floor() == max_z);
}

} // namespace

TEST_CASE("a building lists a wall between both of its lines and none that lacks a line" *
          doctest::test_suite("map_effective")) {
    const khaoz::fp::FpScope scope;
    const posed_wall world;
    const auto places = world.places();
    const effective_source_geometry geometry(scope, places.surface, places.stored, {});
    check_box(geometry.record(posed_wall::wall(world.low_line, world.high_line)), 5, 2, 12, 4);
    CHECK_FALSE(geometry.record(posed_wall::wall(world.low_line, world.hatch)));
    CHECK_FALSE(geometry.record(posed_wall::wall(world.low_line, {"lost", {"high", 0, 0}})));
}

TEST_CASE("a wall has the place of the lines that are here, whether the others are unread or missing" *
          doctest::test_suite("map_effective")) {
    const khaoz::fp::FpScope scope;
    posed_wall world;
    const auto wall = posed_wall::wall(world.low_line, world.high_line);
    check_box(record_extent(scope, wall, world.places()), 5, 2, 12, 4);
    check_box(record_extent(scope, posed_wall::wall(world.low_line, world.hatch), world.places()), 5, 2, 7, 2);
    world.unread = "high";
    check_box(record_extent(scope, wall, world.places()), 5, 2, 7, 2);
    world.unread = {};
    world.absent = "high-line";
    check_box(record_extent(scope, wall, world.places()), 5, 2, 7, 2);
}
