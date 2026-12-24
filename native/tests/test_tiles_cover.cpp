#include "worlddata/tiles/cover_objects.hpp"
#include "worlddata/tiles/cover_surface.hpp"

#include "common/fp_scope.hpp"
#include "tiles_channel_frames.hpp"
#include "tiles_format_replay.hpp"
#include "tiles_inventory.hpp"
#include "tiles_manifest_frame.hpp"
#include "tiles_outcome_rows.hpp"
#include "tiles_placement_replay.hpp"
#include "tiles_product_fixture.hpp"
#include "tiles_world_replay.hpp"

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

manifest_foliage read_foliage(row_reader& input) {
    manifest_foliage layer;
    layer.plane = integer(input);
    layer.origin_x = single(input);
    layer.origin_z = single(input);
    layer.cell_size = single(input);
    layer.width = integer(input);
    layer.height = integer(input);
    auto& density = layer.density.emplace();
    for (auto left = input.count(4); left > 0; --left)
        density.push_back(static_cast<std::byte>(input.word()));
    for (auto left = input.count(4); left > 0; --left)
        layer.allowed_underlays.push_back(static_cast<std::uint16_t>(input.word()));
    layer.exclude_indoors = input.word() != 0;
    layer.exclude_solid_objects = input.word() != 0;
    layer.door_clearance = single(input);
    layer.edge_fade = single(input);
    return layer;
}

/// A world of the placement steps, the collision kind and tags of each archetype, the tags of each object, materials
/// and unloaded regions, then its layers.
cover_world read_cover_world(row_reader& input, test::product_document& document) {
    auto world = read_placement_world(input);
    if (!world.catalog)
        throw std::runtime_error("Expected a catalog");
    auto& catalog = *world.catalog;
    for (auto& archetype : catalog.archetypes) {
        archetype.collision = static_cast<collision_kind>(integer(input));
        archetype.tags = read_tags(input);
    }
    for (auto& body : world.residents)
        for (auto& object : body.objects)
            if (auto tags = read_tags(input); object)
                object->tags = std::move(tags);
    read_materials(input, catalog);
    read_unloaded(input, world.header);
    foliage_rows layers;
    for (auto left = input.count(48); left > 0; --left)
        layers.emplace_back(read_foliage(input));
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

catalog_archetype block_of(manifest_text key, std::int32_t size_x, std::int32_t size_z) {
    catalog_archetype row;
    row.id = key;
    row.key = std::move(key);
    row.source_name = std::string("cover");
    row.size_x = size_x;
    row.size_z = size_z;
    row.collision = collision_kind::solid;
    return row;
}

region_block holding(region_coord coord, std::vector<std::optional<region_object>> objects) {
    auto body = test::empty_region(coord);
    body.objects = std::move(objects);
    return body;
}

foliage_rows layers_on(const std::vector<std::int32_t>& planes) {
    foliage_rows layers;
    for (const auto plane : planes)
        layers.emplace_back().emplace().plane = plane;
    return layers;
}

cover_objects collect(const test::product_publication& world, region_coord region,
                      const std::vector<region_coord>& searched, product_outcome& outcome) {
    const khaoz::fp::FpScope scope;
    return collect_cover_objects(scope, product_view_of(*world.snapshot, product_need::catalog), layers_on({0, 1, 0}),
                                 region, searched, outcome);
}

} // namespace

TEST_CASE("FootprintsEndWhereTheWorldDoes" * doctest::test_suite("tiles_cover")) {
    test::product_document document;
    const auto world = document.publish(
        test::catalog_world({holding(last_region, {test::stored_object("wide", {last_tile - 1, last_tile, 0}),
                                                   test::stored_object("wide", {last_tile, last_tile - 1, 0}, 1)}),
                             holding(home, {test::stored_object("vast", {5, 7, 0})}), holding(first_region, {})},
                            {block_of("wide", 9, 1), block_of("vast", last_tile, last_tile)}));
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
    test::product_document document;
    const auto world = document.publish(test::catalog_world(
        {holding(home, {test::stored_object("block", {3, 4, 0}), door, test::stored_object("gone", {5, 5, 0})}),
         holding(east, {test::stored_object("block", {64, 4, 0}), std::nullopt})},
        {block_of("block", 1, 1)}));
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
