#include "worlddata/tiles/cover_objects.hpp"
#include "worlddata/tiles/cover_surface.hpp"

#include "common/fp_scope.hpp"
#include "tiles_channel_frames.hpp"
#include "tiles_cover_edits.hpp"
#include "tiles_cover_fixture.hpp"
#include "tiles_cover_frames.hpp"
#include "tiles_format_replay.hpp"
#include "tiles_inventory.hpp"
#include "tiles_manifest_frame.hpp"
#include "tiles_outcome_rows.hpp"
#include "tiles_product_fixture.hpp"
#include "tiles_world_replay.hpp"
#include "worlddata/tiles/cover_settings.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <memory>
#include <optional>
#include <ostream>
#include <stdexcept>
#include <string>
#include <utility>
#include <vector>

#include <doctest/doctest.h>

namespace khaoz::worlddata::tiles::trace {
namespace {

struct cover_world {
    std::shared_ptr<const version> snapshot;
    foliage_rows layers;
};

cover_world read_cover_world(row_reader& input, test::product_document& document) {
    auto [world, layers] = read_cover_scene(input);
    return {document.publish(world).snapshot, std::move(layers)};
}

template <class Visit> void sample_fields(const cover_sample& sample, const Visit& visit) {
    visit(1, field_type::f32, "height", sample.height);
    visit(2, field_type::f32, "normal.x", sample.normal.x);
    visit(3, field_type::f32, "normal.y", sample.normal.y);
    visit(4, field_type::f32, "normal.z", sample.normal.z);
    visit(5, field_type::f32, "density", sample.density);
    visit(6, field_type::u8, "reason", static_cast<std::uint8_t>(sample.reason));
    visit(7, field_type::u16, "visible_material", sample.visible_material);
}

} // namespace

void replay_cover(const tile_command& step, row_sink& sink) {
    row_reader input(step.input.payload);
    REQUIRE(input.word() == 1);
    REQUIRE(inventory_member(step.entry, "operation").string() == "sample-cover");
    test::product_document document;
    std::vector<cover_world> worlds(input.count(ground_world_bytes));
    for (auto& world : worlds)
        world = read_cover_world(input, document);
    manifest_frame rows;
    text_table table(step.input.step, "samples");
    std::uint32_t answer = 0;
    for (const auto& [snapshot, layers] : worlds)
        for (row_reader queries(input.remaining()); !queries.remaining().empty(); ++answer) {
            const auto rx = integer(queries), rz = integer(queries);
            const auto& layer = required_row(layers.at(queries.word()));
            const bool smooth = queries.word() != 0;
            const auto x = single(queries), z = single(queries);
            const auto view = product_view_of(*snapshot, product_need::catalog);
            product_outcome outcome;
            const auto objects = collect_cover_objects(step.scope, view, layers, {rx, rz}, view.order, outcome);
            REQUIRE_FALSE(outcome.failed());
            const auto sample =
                sample_cover(step.scope, view, {layer, objects.on(layer.plane), smooth}, {x, z}, outcome);
            if (!add_failure(rows, outcome))
                answer_rows(rows, answer).add(table, [&](const auto& visit) { sample_fields(sample, visit); });
        }
    sink.append(step, rows.encode(step.input.step));
}

} // namespace khaoz::worlddata::tiles::trace

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;
namespace test = khaoz::test;

constexpr auto last_tile = std::numeric_limits<std::int32_t>::max(),
               first_tile = std::numeric_limits<std::int32_t>::min();
constexpr region_coord home{0, 0}, last_region{last_tile / 64, last_tile / 64},
    first_region{first_tile / 64, first_tile / 64};

region_block holding(region_coord coord, std::vector<std::optional<region_object>> objects) {
    auto body = test::empty_region(coord);
    body.objects = std::move(objects);
    return body;
}

/// Their clearance is wide enough for every door of these worlds.
foliage_rows layers_on(const std::vector<std::int32_t>& planes) {
    foliage_rows layers;
    for (const auto plane : planes) {
        auto& layer = layers.emplace_back().emplace();
        layer.plane = plane;
        layer.door_clearance = 1.0F;
    }
    return layers;
}

cover_objects collect(const test::product_publication& world, region_coord region,
                      const std::vector<region_coord>& searched, product_outcome& outcome) {
    const khaoz::fp::FpScope scope;
    return collect_cover_objects(scope, product_view_of(*world.snapshot, product_need::catalog), layers_on({0, 1, 0}),
                                 region, searched, outcome);
}

/// The marked tiles and the doors of a region. An archetype that no object uses makes the second reach endless, and the
/// answers have to stay the same.
std::size_t taken_either_way(const version& snapshot, region_coord region) {
    const khaoz::fp::FpScope scope;
    const auto view = product_view_of(snapshot, product_need::catalog);
    auto rows = *view.catalog;
    rows.archetypes.push_back(test::cover::cover_archetype("vast", {first_tile, 1}));
    auto endless = view;
    endless.catalog = &rows;
    product_outcome outcome;
    const auto& layers = foliage_of(snapshot);
    const auto found = collect_cover_objects(scope, view, layers, region, view.order, outcome),
               every = collect_cover_objects(scope, endless, layers, region, view.order, outcome);
    REQUIRE_FALSE(outcome.failed());
    REQUIRE(found.planes.size() == every.planes.size());
    const auto [west, south, width, height] = sampled_window(scope, view, region);
    std::size_t taken = 0, different = 0;
    for (std::size_t index = 0; index < found.planes.size(); ++index) {
        const auto &some = found.planes[index], &all = every.planes[index];
        for (std::int32_t row = 0; row < height; ++row)
            for (std::int32_t column = 0; column < width; ++column) {
                const tile_coord tile{wrap_add(west, column), wrap_add(south, row), 0};
                const bool solid = all.solid.holds(tile), roofed = all.roofed.holds(tile);
                taken += (solid ? 1U : 0U) + (roofed ? 1U : 0U);
                different += some.solid.holds(tile) != solid || some.roofed.holds(tile) != roofed ? 1U : 0U;
            }
        taken += all.doors.size();
        const auto same = [](planar_point left, planar_point right) { return left.x == right.x && left.z == right.z; };
        CHECK(std::ranges::equal(some.doors, all.doors, same));
    }
    CHECK(different == 0);
    return taken;
}

struct edge_world {
    float door_clearance, tile_size;
    /// The clearance in whole tiles, rounded up.
    std::int32_t clearance;
};
constexpr std::int32_t edge_side = 9;

/// Solids, roofs and doors with sides of nine tiles and of minus nine, anchored from both edges of a region outward
/// until well past the reach. The turned ones do it along the other axis.
test::product_input world_around(region_coord region, const edge_world& edges) {
    auto layer = test::cover::grass_on();
    layer.door_clearance = edges.door_clearance;
    auto world = test::cover::planted_world({region}, {layer});
    world.header.tile_size = edges.tile_size;
    auto& archetypes = world.catalog.emplace().archetypes;
    for (const std::int32_t side : {edge_side, -edge_side}) {
        const auto name = [&](const char* kind) { return kind + std::to_string(side); };
        archetypes.push_back(test::cover::cover_archetype(name("solid"), {side, 1}));
        archetypes.push_back(test::cover::cover_archetype(name("roof"), {side, 1}, collision_kind::none));
        archetypes.back().is_roof = true;
        archetypes.push_back(test::cover::cover_archetype(name("door"), {side, 1}, collision_kind::none));
        archetypes.back().tags = manifest_text_rows{std::string("door")};
    }
    auto& objects = world.residents.front().objects;
    const std::int64_t x = std::int64_t{region.rx} * 64, z = std::int64_t{region.rz} * 64;
    const auto put = [&](std::int64_t along, std::int32_t across) {
        for (const auto& row : archetypes)
            for (const std::int32_t turn : {0, 1}) {
                const auto east = x + (turn == 0 ? along : across), north = z + (turn == 0 ? across : along);
                if (std::min(east, north) >= first_tile && std::max(east, north) <= last_tile)
                    objects.emplace_back(test::stored_object(
                        row.key,
                        {static_cast<std::int32_t>(east), static_cast<std::int32_t>(north), row.is_roof ? 1 : 0},
                        turn));
            }
    };
    for (std::int32_t step = 0; step < edge_side + edges.clearance + 80; ++step) {
        put(-step, step % 64);
        put(63 + step, step % 64);
    }
    return world;
}

} // namespace

TEST_CASE("FootprintsEndWhereTheWorldDoes" * doctest::test_suite("tiles_cover")) {
    test::product_document document;
    const auto world = document.publish(test::catalog_world(
        {holding(last_region, {test::stored_object("wide", {last_tile - 1, last_tile, 0}),
                               test::stored_object("wide", {last_tile, last_tile - 1, 0}, 1)}),
         holding(home, {test::stored_object("vast", {5, 7, 0})}), holding(first_region, {})},
        {test::cover::cover_archetype("wide", {9, 1}), test::cover::cover_archetype("vast", {last_tile, last_tile})}));
    product_outcome outcome;
    const std::vector<region_coord> all{last_region, home, first_region};
    struct expected_tile {
        region_coord region;
        std::int32_t x, z;
        bool solid;
    };
    for (const auto& [region, x, z, solid] :
         std::array{expected_tile{home, 5, 7, true}, expected_tile{home, 4, 7, false}, expected_tile{home, 5, 6, false},
                    expected_tile{home, 64, 64, true}, expected_tile{last_region, last_tile, last_tile, true},
                    expected_tile{last_region, last_tile - 1, last_tile, true},
                    expected_tile{last_region, first_tile, last_tile, false},
                    expected_tile{last_region, last_tile, first_tile, false},
                    expected_tile{first_region, last_tile, last_tile, true},
                    expected_tile{first_region, first_tile, last_tile, false},
                    expected_tile{first_region, last_tile, first_tile, false},
                    expected_tile{first_region, first_tile, first_tile, false}}) {
        CAPTURE(region.rx);
        CAPTURE(x);
        CAPTURE(z);
        const auto objects = collect(world, region, all, outcome);
        CHECK(objects.on(0).solid.holds({x, z, 0}) == solid);
    }
    // Without the object that reaches every end, the turned ones still stop there.
    const auto stopped = collect(world, first_region, {last_region}, outcome);
    CHECK(stopped.on(0).solid.holds({last_tile, last_tile, 0}));
    CHECK_FALSE(stopped.on(0).solid.holds({first_tile, last_tile, 0}));
    CHECK_FALSE(stopped.on(0).solid.holds({last_tile, first_tile, 0}));
    CHECK_FALSE(outcome.failed());
}

TEST_CASE("OnlyTheObjectsOfTheNamedRegionsCount" * doctest::test_suite("tiles_cover")) {
    constexpr region_coord east{1, 0}, absent{7, 7};
    auto door = test::stored_object("block", {6, 5, 0});
    door.tags = manifest_text_rows{std::nullopt, std::u16string(u"DooR")};
    // One metre from the region, which is just out of reach.
    auto beyond = door;
    beyond.archetype_id = std::string("pair");
    beyond.x = 64;
    test::product_document document;
    const auto world = document.publish(test::catalog_world(
        {holding(home, {test::stored_object("block", {3, 4, 0}), door, test::stored_object("gone", {5, 5, 0}), beyond}),
         holding(east, {test::stored_object("block", {64, 4, 0}), std::nullopt})},
        {test::cover::cover_archetype("block", {1, 1}), test::cover::cover_archetype("pair", {2, 1})}));
    product_outcome outcome;
    const auto none = collect(world, home, {}, outcome), found = collect(world, home, {absent, home}, outcome);
    REQUIRE_FALSE(outcome.failed());
    CHECK(found.planes.size() == 2);
    CHECK_FALSE(none.on(0).solid.holds({3, 4, 0}));
    CHECK(found.on(0).solid.holds({3, 4, 0}));
    CHECK_FALSE(found.on(1).solid.holds({3, 4, 0}));
    CHECK_FALSE(found.on(0).solid.holds({5, 5, 0}));
    CHECK_FALSE(found.on(0).solid.holds({64, 4, 0}));
    REQUIRE(found.on(0).doors.size() == 1);
    CHECK(found.on(0).doors.front().x == 6.5F);
    CHECK(found.on(0).doors.front().z == -5.5F);
    CHECK((none.on(0).doors.empty() && found.on(1).doors.empty()));

    const auto failed = collect(world, home, {home, east}, outcome);
    CHECK(failed.planes.empty());
    CHECK(outcome.kind == KHAOZ_TILES_OUTCOME_NULL_REFERENCE);
    CHECK((outcome.region == east));
    CHECK((outcome.index == 1U));
}

TEST_CASE("AnAnchorCountsUpToTheReachAroundTheWorld" * doctest::test_suite("tiles_cover")) {
    constexpr std::int64_t reach = 40;
    struct axis_case {
        std::int32_t first, size, before, past;
    };
    // The last two windows go on behind the end of the world.
    for (const auto& [first, size, before, past] :
         std::array{axis_case{-1, 67, -41, 105}, axis_case{100, 1, 60, 140},
                    axis_case{last_tile, 67, last_tile - 40, first_tile + 105},
                    axis_case{last_tile - 10, 12, last_tile - 50, first_tile + 40}}) {
        CAPTURE(first);
        const anchor_range columns({first, 0, size, 10}, reach), rows({0, first, 10, size}, reach);
        for (const auto& [tile, counts] :
             std::array{std::pair(first, true), std::pair(before, true), std::pair(wrap_add(before, -1), false),
                        std::pair(past, true), std::pair(wrap_add(past, 1), false)}) {
            CAPTURE(tile);
            CHECK(columns.holds(tile, 5) == counts);
            CHECK(rows.holds(5, tile) == counts);
        }
        CHECK_FALSE(columns.holds(first, 50));
        CHECK_FALSE(rows.holds(50, first));
    }
}

TEST_CASE("AnObjectOutOfReachTakesNothing" * doctest::test_suite("tiles_cover")) {
    constexpr std::array<edge_world, 4> edges{
        {{0.5F, 1.0F, 1}, {30.0F, 1.0F, 30}, {30.2F, 1.0F, 31}, {30.0F, 0.5F, 60}}};
    // Around the last ones a float holds every sixty-fourth tile only.
    constexpr std::array<region_coord, 5> regions{
        {home, first_region, {33554430, 33554430}, {8388608, 8388608}, {-8388609, -8388609}}};
    for (const auto& edge : edges) {
        CAPTURE(edge.door_clearance);
        CAPTURE(edge.tile_size);
        for (const auto region : regions) {
            CAPTURE(region.rx);
            test::product_document document;
            const auto world = document.publish(world_around(region, edge));
            CHECK(taken_either_way(*world.snapshot, region) != 0);
        }
        test::product_document document;
        const auto world = document.publish(world_around(home, edge));
        const khaoz::fp::FpScope scope;
        const auto view = product_view_of(*world.snapshot, product_need::catalog);
        const auto anchors =
            anchors_around(scope, view, foliage_of(*world.snapshot), sampled_window(scope, view, home));
        // The window of the region has one more tile to each side.
        const auto reach = edge_side + edge.clearance + 2;
        for (const auto& [tile, counts] : std::array{std::pair(-1 - reach, true), std::pair(-2 - reach, false),
                                                     std::pair(65 + reach, true), std::pair(66 + reach, false)}) {
            CAPTURE(tile);
            CHECK(anchors.holds(tile, 5) == counts);
            CHECK(anchors.holds(5, tile) == counts);
        }
    }
    for (const auto& script : test::channels::cover_edit_scripts()) {
        CAPTURE(script.name);
        test::product_document document;
        auto input = script.world;
        const auto compare = [&] {
            const auto world = document.publish(input);
            for (const auto& body : input.residents)
                static_cast<void>(taken_either_way(*world.snapshot, body.coord));
        };
        compare();
        for (const auto& edit : script.edits) {
            CAPTURE(edit.name);
            edit.change(input);
            input.same_catalog = !edit.selects_catalog;
            compare();
        }
    }
}
