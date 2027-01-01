#include "map_window_oracle_content.hpp"
#include "map_window_oracle_fixture.hpp"
#include "map_window_oracle_windows.hpp"

#include "map_open_folder.hpp"
#include "worlddata/map/space_geometry.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

namespace {

using namespace map_window_oracle;

comparison compare_presence(std::string_view document, const window_case& window, std::string_view assets = {}) {
    save_sample("seed-" + std::string(window.map) + ".json", document);
    if (export_only())
        return {outcome::equal, {}};
    const auto map = map_trace::opened(open_map::from_memory(document));
    return compare_window(*map, capture_fixture(*map, assets), window, {.narrow = narrow_scene, .whole = whole_scene});
}

} // namespace

TEST_CASE("a stair beside a moved floor does not corrupt its window" * doctest::test_suite("map_window_oracle")) {
    const auto sample = make_crossed_floors(0);
    const window_case window{"crossed-floor-stair", 16, scope_for(512.25F, -1.75F, 513.75F, -.25F)};
    const auto answer = compare_presence(sample.document, window, sample.assets);
    CHECK_MESSAGE(answer.result == outcome::equal, answer.description);
}

TEST_CASE("a wall beside a moved floor does not corrupt its window" * doctest::test_suite("map_window_oracle")) {
    const auto sample = make_crossed_floors(1);
    const window_case window{"crossed-floor-wall", 33, scope_for(576.25F, -1.75F, 577.75F, -.25F)};
    const auto answer = compare_presence(sample.document, window, sample.assets);
    CHECK_MESSAGE(answer.result == outcome::equal, answer.description);
}

TEST_CASE("an opening in the window is held without a link" * doctest::test_suite("map_window_oracle_presence")) {
    const window_case window{"unlinked-opening", 0, scope_for(.75F, .75F, 1.25F, 1.25F, scene_channels::rooms)};
    const auto answer = compare_presence(make_unlinked_opening_map(), window);
    CHECK_MESSAGE(answer.result == outcome::equal, answer.description);
}

TEST_CASE("the whole footprint of a cell inside the window is held" *
          doctest::test_suite("map_window_oracle_presence")) {
    const window_case window{"grounded-room", 0, scope_for(-63.75F, -63.75F, -63.25F, -63.25F, scene_channels::rooms)};
    const auto answer = compare_presence(make_map(0).document, window);
    CHECK_MESSAGE(answer.result == outcome::equal, answer.description);
}

TEST_CASE("the ground of a present raw cell is not held only for its rim" *
          doctest::test_suite("map_window_oracle_presence")) {
    const window_case window{"drawable-cell", 0, scope_for(2, 2, 2.25F, 2.25F, scene_channels::terrain)};
    const auto answer = compare_presence(make_slanted_soft_map(false), window);
    CHECK_MESSAGE(answer.result == outcome::equal, answer.description);
    if (!export_only()) {
        CHECK(answer.cut.narrow_triangles > 0);
        CHECK(answer.cut.whole_triangles > 0);
    }
}

TEST_CASE("an authored seat answers against raw floor geometry" * doctest::test_suite("map_window_oracle_presence")) {
    const auto generated = make_moved_seat_map();
    const auto site = generated.borders.front();
    const window_case window{
        "raw-seat", 0,
        scope_for(site.x - .25F, site.z - .25F, site.x + .25F, site.z + .25F, scene_channels::placements)};
    const auto answer = compare_presence(generated.document, window, generated.assets);
    CHECK_MESSAGE(answer.result == outcome::equal, answer.description);
    CHECK(answer.compared[compared_kind::seats] != 0);
}

TEST_CASE("a visible authored roof is present in both roof answers" *
          doctest::test_suite("map_window_oracle_presence")) {
    const auto generated = make_map(static_cast<std::uint32_t>(map_kind::buildings));
    const window_case window{"raw-roof", 0, scope_for(.4F, .15F, .9F, .8F, scene_channels::rooms)};
    const auto answer = compare_presence(generated.document, window, generated.assets);
    CHECK_MESSAGE(answer.result == outcome::equal, answer.description);
}

TEST_CASE("a body with a visible raw water region is returned" * doctest::test_suite("map_window_oracle_presence")) {
    const auto generated = make_map(static_cast<std::uint32_t>(map_kind::water));
    const window_case window{"raw-water", 0, scope_for(-3, -3, 3, 2, scene_channels::water)};
    const auto answer = compare_presence(generated.document, window, generated.assets);
    CHECK_MESSAGE(answer.result == outcome::equal, answer.description);
    if (!export_only())
        CHECK(answer.compared[compared_kind::water_bodies] > 0);
}

TEST_CASE("raw foliage support generates the plants in the window" *
          doctest::test_suite("map_window_oracle_presence")) {
    const auto generated = make_map(static_cast<std::uint32_t>(map_kind::plants));
    const window_case window{"raw-plants", 0, scope_for(-4.5F, -4, 3.5F, 2, scene_channels::foliage)};
    const auto answer = compare_presence(generated.document, window, generated.assets);
    CHECK_MESSAGE(answer.result == outcome::equal, answer.description);
    if (!export_only())
        CHECK(answer.compared[compared_kind::plants] > 0);
}

TEST_CASE("saved model and building geometry stays at its authored world position" *
          doctest::test_suite("map_window_oracle_placed_geometry")) {
    struct placed_vertex {
        std::string_view surface;
        std::int64_t x;
        std::int64_t z;
    };
    constexpr std::array points{placed_vertex{"a/ceiling", 2836958, -4362716},
                                placed_vertex{"prefab/a/Surface/deck%2Fdeck-support%2Ffloor", 2836958, -4362716},
                                placed_vertex{"b/ceiling", 13561549, -4905674}};
    constexpr std::int64_t coordinate_grid = 1'048'576;
    const auto map = map_trace::opened(open_map::from_file("fixtures/map/maps/yard/whole.json"));
    const auto generation = capture_fixture(*map, "yard");
    const khaoz::fp::FpScope fp;
    for (const auto& point : points) {
        CAPTURE(point.surface);
        exact_xz expected;
        REQUIRE(exact_value::make(point.x, coordinate_grid, expected.x) == exact_status::ok);
        REQUIRE(exact_value::make(point.z, coordinate_grid, expected.z) == exact_status::ok);
        const auto x = expected.x.to_single(), z = expected.z.to_single();
        const auto scope = scope_for(x - .25F, z - .25F, x + .25F, z + .25F, scene_channels::terrain);
        const auto check = [&](const scene_acquisition_result& acquired) {
            REQUIRE(acquired.status == scoped_scene_status::complete_for_scope);
            REQUIRE(acquired.scene);
            const auto view = acquired.scene->surface_view();
            const auto* floor = view.surface(point.surface);
            if (!floor) {
                FAIL("Missing authored building surface " << point.surface);
                return;
            }
            REQUIRE(view.patch({point.surface, 0, 0}).payload);
            const auto placement = pose_for(floor->pose);
            const auto vertex = surface_vertex(fp, floor->ground.frame, pose_ptr(placement), {1, 1, 1});
            if (const auto* actual = std::get_if<exact_xz>(&vertex)) {
                CHECK(actual->x == expected.x);
                CHECK(actual->z == expected.z);
            } else {
                FAIL("Authored building vertex could not be placed");
            }
        };
        CAPTURE("narrow");
        check(narrow_scene(*map, generation, scope));
        CAPTURE("whole");
        check(whole_scene(*map, generation, scope));
    }
}

TEST_CASE("seam and ring carriers give held stairs their position" *
          doctest::test_suite("map_window_oracle_carrier_controls")) {
    for (const auto choice : {stair_carrier::seam, stair_carrier::ring}) {
        const auto seam = choice == stair_carrier::seam;
        const auto scope = seam ? scope_for(175.75F, .25F, 176.25F, 1.25F) : scope_for(.25F, .25F, .75F, .75F);
        const window_case window{seam ? "seam-stair-near" : "ring-stair-near", 0, scope};
        const auto answer = compare_presence(make_carried_stair_map(choice, false), window);
        CHECK_MESSAGE(answer.result == outcome::equal, answer.description);
        if (!export_only())
            CHECK(answer.compared[compared_kind::links] > 0);
    }
}

TEST_CASE("a stair stored away from its seam still crosses the window" *
          doctest::test_suite("map_window_oracle_seam_stair")) {
    const window_case window{"seam-stair-far", 0, scope_for(175.75F, .25F, 176.25F, 1.25F)};
    const auto answer = compare_presence(make_carried_stair_map(stair_carrier::seam, true), window);
    CHECK_MESSAGE(answer.result == outcome::equal, answer.description);
    if (!export_only())
        CHECK(answer.compared[compared_kind::links] > 0);
}

TEST_CASE("a map stair stored away from its room ring is visible inside that ring" *
          doctest::test_suite("map_window_oracle_map_ring_stair")) {
    const window_case window{"ring-stair-far", 0, scope_for(.25F, .25F, .75F, .75F)};
    const auto answer = compare_presence(make_carried_stair_map(stair_carrier::ring, true), window);
    MESSAGE("ring carrier windows=1 missing=" << (answer.result == outcome::equal ? 0 : 1));
    CHECK_MESSAGE(answer.result == outcome::equal, answer.description);
    if (!export_only())
        CHECK(answer.compared[compared_kind::links] > 0);
}

TEST_CASE("points and short lines inside authored cells retain their records" *
          doctest::test_suite("map_window_oracle_degenerate")) {
    using endpoints = std::array<float, 4>;
    constexpr std::array opening{endpoints{.5F, .5F, .5F, .5F}, endpoints{.375F, .5F, .625F, .5F}};
    constexpr std::array footprint{endpoints{-63.5F, -63.5F, -63.5F, -63.5F},
                                   endpoints{-63.625F, -63.5F, -63.375F, -63.5F}};
    const auto check = [&](std::string_view name, const auto& cases, std::string_view document) {
        for (const auto& box : cases) {
            const window_case window{name, 0, scope_for(box[0], box[1], box[2], box[3], scene_channels::rooms)};
            const auto answer = compare_presence(document, window);
            CHECK_MESSAGE(answer.result == outcome::equal, answer.description);
        }
    };
    check("point-in-opening", opening, make_unlinked_opening_map());
    check("point-in-footprint", footprint, make_map(0).document);
    check("point-in-ring", opening, make_carried_stair_map(stair_carrier::ring, false));
}

TEST_CASE("height and role filters still require eligible authored ground" *
          doctest::test_suite("map_window_oracle_filters")) {
    auto scope = scope_for(2, 2, 2.25F, 2.25F, scene_channels::terrain);
    constexpr std::array roles{surface_role::support_floor};
    scope.surfaces.roles = roles;
    scope.surfaces.min_y = .125F;
    scope.surfaces.max_y = .5F;
    const auto answer = compare_presence(make_slanted_soft_map(false), {"height-and-role-ground", 0, scope});
    CHECK_MESSAGE(answer.result == outcome::equal, answer.description);
    if (!export_only())
        CHECK(answer.cut.narrow_triangles > 0);
}

TEST_CASE("a rooms query retains the wall that crosses it" * doctest::test_suite("map_window_oracle_filters")) {
    const auto generated = make_map(static_cast<std::uint32_t>(map_kind::far_wall));
    const auto wall = generated.borders.front();
    const auto scope = scope_for(wall.x + .25F, -.25F, wall.x + .75F, .25F, scene_channels::rooms);
    const auto answer = compare_presence(generated.document, {"wall-in-rooms-query", 0, scope}, generated.assets);
    CHECK_MESSAGE(answer.result == outcome::equal, answer.description);
}

TEST_CASE("a terrain query retains the footprint on a requested space" *
          doctest::test_suite("map_window_oracle_filters")) {
    constexpr std::array<std::string_view, 1> spaces{"outdoor"};
    auto scope = scope_for(-63.75F, -63.75F, -63.25F, -63.25F, scene_channels::terrain);
    scope.surfaces.space_ids = std::span(spaces);
    const auto answer = compare_presence(make_map(0).document, {"space-filtered-footprint", 0, scope});
    CHECK_MESSAGE(answer.result == outcome::equal, answer.description);
}
