#include "worlddata/tiles/archetypes_channel.hpp"
#include "worlddata/tiles/objects_channel.hpp"
#include "worlddata/tiles/world_description.hpp"

#include "common/fp_scope.hpp"
#include "doctest_shared_ptr.hpp"
#include "tiles_channel_frames.hpp"
#include "tiles_filed_fixture.hpp"
#include "tiles_format_replay.hpp"
#include "tiles_inventory.hpp"
#include "tiles_manifest_frame.hpp"
#include "tiles_placement_replay.hpp"
#include "tiles_product_fixture.hpp"
#include "tiles_walk_fixture.hpp"
#include "tiles_world_replay.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <memory>
#include <optional>
#include <ostream>
#include <string>
#include <string_view>
#include <vector>

#include <doctest/doctest.h>

namespace khaoz::worlddata::tiles::trace {
namespace {

constexpr std::uint32_t build_objects = 7, build_archetypes = 8, describe_world = 9;

template <class Visit> void object_fields(const objects_channel& channel, const object_row& row, const Visit& visit) {
    visit(140, field_type::u32, "object_slot", row.object_slot);
    visit(141, field_type::i64, "object_id", row.object_id);
    visit(142, field_type::raw_utf16le, "archetype_key", text_of(channel.text_utf16le, row.archetype_key));
    visit(143, field_type::i32, "anchor_tile.x", row.anchor_tile.x);
    visit(144, field_type::i32, "anchor_tile.z", row.anchor_tile.z);
    visit(145, field_type::i32, "anchor_tile.plane", row.anchor_tile.plane);
    visit(146, field_type::i32, "raw_rotation", row.raw_rotation);
    const auto& placed = row.placement;
    visit(147, field_type::boolean, "placement.resolved", flag(placed.resolved));
    visit(148, field_type::boolean, "placement.roof", flag(placed.roof));
    visit(149, field_type::i32, "placement.rotated_size_x", placed.rotated_size_x);
    visit(150, field_type::i32, "placement.rotated_size_z", placed.rotated_size_z);
    visit(151, field_type::f32, "placement.anchor_local_x", placed.anchor_local_x);
    visit(152, field_type::f32, "placement.anchor_local_z", placed.anchor_local_z);
    visit(153, field_type::f32, "placement.anchor_y", placed.anchor_y);
    visit(154, field_type::f32, "placement.yaw_radians", placed.yaw_radians);
}

template <class Visit>
void archetype_fields(const archetypes_channel& channel, const archetype_row& row, const Visit& visit) {
    const auto text = [&](std::uint32_t id, std::string_view name, text_range range) {
        visit(id, field_type::raw_utf16le, name, text_of(channel.text_utf16le, range));
    };
    text(160, "key", row.key);
    text(161, "mesh", row.mesh);
    text(162, "lod_mesh", row.lod_mesh);
    text(163, "source_name", row.source_name);
    visit(164, field_type::boolean, "is_file", flag(row.is_file));
    visit(165, field_type::boolean, "roof", flag(row.roof));
    visit(166, field_type::i32, "size_x", row.size_x);
    visit(167, field_type::i32, "size_z", row.size_z);
    visit(168, field_type::f32, "yaw_offset_degrees", row.yaw_offset_degrees);
    visit(169, field_type::i32, "collision", static_cast<std::int32_t>(row.collision));
    visit(170, field_type::u32, "tag_offset", row.tag_offset);
    visit(171, field_type::u32, "tag_count", row.tag_count);
}

template <class Visit> void region_fields(region_coord region, std::uint32_t first, const Visit& visit) {
    visit(first, field_type::i32, "rx", region.rx);
    visit(first + 1, field_type::i32, "rz", region.rz);
}

catalog_archetype read_catalog_archetype(row_reader& input) {
    catalog_archetype row;
    row.key = required_row(read_optional_text(input));
    row.id = read_optional_text(input);
    row.mesh_ref = read_optional_text(input);
    row.lod_mesh_ref = read_optional_text(input);
    row.size_x = integer(input);
    row.size_z = integer(input);
    row.yaw_offset_degrees = single(input);
    row.collision = static_cast<collision_kind>(integer(input));
    row.is_roof = input.word() != 0;
    if (input.word() != 0) {
        auto& tags = row.tags.emplace();
        for (auto left = input.count(4); left > 0; --left)
            tags.push_back(read_optional_text(input));
    }
    row.source_name = required_row(read_optional_text(input));
    row.is_file = input.word() != 0;
    return row;
}

test::product_input read_archetype_world(row_reader& input) {
    auto world = test::empty_world();
    auto& archetypes = world.catalog.emplace().archetypes;
    for (auto left = input.count(48); left > 0; --left)
        archetypes.push_back(read_catalog_archetype(input));
    return world;
}

std::vector<region_coord> read_regions(row_reader& input) {
    std::vector<region_coord> regions;
    for (auto left = input.count(8); left > 0; --left) {
        const auto rx = integer(input), rz = integer(input);
        regions.push_back({rx, rz});
    }
    return regions;
}

/// Planes, tile size, plane height, the residents in the order of the document, then the unloaded regions. It selects
/// no catalog.
test::product_input read_described_world(row_reader& input) {
    const auto planes = integer(input);
    auto world = test::empty_world(planes);
    world.header.tile_size = single(input);
    world.header.plane_height = single(input);
    for (const auto region : read_regions(input))
        world.residents.push_back(test::empty_region(region, static_cast<std::size_t>(planes)));
    auto& unloaded = world.header.regions.emplace();
    for (const auto region : read_regions(input))
        unloaded.emplace_back(manifest_region{region.rx, region.rz, std::string("AbC")});
    return world;
}

using held_worlds = std::vector<std::shared_ptr<const version>>;

void answer_objects(const tile_command& step, const held_worlds& worlds, byte_span asked, manifest_frame& rows) {
    text_table origins(step.input.step, "origins"), objects(step.input.step, "objects");
    std::uint32_t answer = 0;
    for (const auto& world : worlds)
        for (row_reader queries(asked); !queries.remaining().empty(); ++answer) {
            const auto rx = integer(queries), rz = integer(queries), plane = integer(queries);
            const auto channel =
                built<objects_channel>(*world, product_need::catalog, {answer, {rx, rz}, plane},
                                       [&](auto&&... with) { return build_objects_channel(step.scope, with...); });
            answer_rows out(rows, answer);
            out.count(1, channel->objects.size());
            out.add(origins, [&](const auto& visit) { origin_fields(channel->origin, visit); });
            for (const auto& row : channel->objects)
                out.add(objects, [&](const auto& visit) { object_fields(*channel, row, visit); });
        }
}

void answer_archetypes(const tile_command& step, const held_worlds& worlds, manifest_frame& rows) {
    text_table archetypes(step.input.step, "archetypes"), tags(step.input.step, "tags");
    std::uint32_t answer = 0;
    for (const auto& world : worlds) {
        const auto channel =
            build_archetypes_channel(product_view_of(*world, product_need::catalog), world->generation());
        REQUIRE(channel);
        CHECK(channel->generation == world->generation());
        answer_rows out(rows, answer++);
        out.count(1, channel->archetypes.size());
        out.count(2, channel->tags.size());
        for (const auto& row : channel->archetypes)
            out.add(archetypes, [&](const auto& visit) { archetype_fields(*channel, row, visit); });
        for (const auto tag : channel->tags)
            out.add(tags, [&](const auto& visit) {
                visit(172, field_type::raw_utf16le, "tag", text_of(channel->text_utf16le, tag));
            });
    }
}

void answer_descriptions(const tile_command& step, const held_worlds& worlds, manifest_frame& rows) {
    text_table facts(step.input.step, "worlds"), resident(step.input.step, "resident"),
        unloaded(step.input.step, "unloaded");
    std::uint32_t answer = 0;
    for (const auto& world : worlds) {
        const auto described =
            build_world_description(product_view_of(*world, product_need::world), world->generation());
        REQUIRE(described);
        CHECK(described->generation == world->generation());
        answer_rows out(rows, answer++);
        out.count(1, described->resident.size());
        out.count(2, described->known_unloaded.size());
        out.add(facts, [&](const auto& visit) {
            visit(180, field_type::i32, "plane_count", described->plane_count);
            visit(181, field_type::f32, "metres_per_tile", described->metres_per_tile);
        });
        for (const auto region : described->resident)
            out.add(resident, [&](const auto& visit) { region_fields(region, 182, visit); });
        for (const auto region : described->known_unloaded)
            out.add(unloaded, [&](const auto& visit) { region_fields(region, 184, visit); });
    }
}

} // namespace

void replay_object_channels(const tile_command& step, row_sink& sink) {
    row_reader input(step.input.payload);
    const auto operation = input.word();
    REQUIRE((operation >= build_objects && operation <= describe_world));
    constexpr std::array<std::string_view, 3> names{"build-objects", "build-archetypes", "describe-world"};
    REQUIRE(inventory_member(step.entry, "operation").string() == names.at(operation - build_objects));

    constexpr std::array readers{read_placement_world, read_archetype_world, read_described_world};
    test::product_document document;
    held_worlds worlds(input.count(4));
    for (auto& world : worlds)
        world = document.publish(readers.at(operation - build_objects)(input)).snapshot;
    manifest_frame rows;
    if (operation == build_objects) {
        answer_objects(step, worlds, input.remaining(), rows);
    } else {
        input.end();
        (operation == build_archetypes ? answer_archetypes : answer_descriptions)(step, worlds, rows);
    }
    sink.append(step, rows.encode(step.input.step));
}

} // namespace khaoz::worlddata::tiles::trace

namespace {
using namespace khaoz::worlddata::tiles;
namespace test = khaoz::test;
using khaoz::worlddata::version;
using test::stored_object;
using test::walk::level;
using test::walk::walkable;
using trace::channel_text;
using trace::little_endian;

constexpr region_coord home{0, 0};

std::shared_ptr<const objects_channel> read_objects(const version& world, product_outcome& outcome) {
    const khaoz::fp::FpScope scope;
    return build_objects_channel(scope, product_view_of(world, product_need::catalog), 7, home, 0, outcome);
}

} // namespace

TEST_SUITE("tiles_object_channels") {
    TEST_CASE("AnUnresolvedObjectKeepsItsRow") {
        auto gone = stored_object("gone", {-5, 70, 0}, -6);
        gone.id = -3'000'000'000'000;
        test::product_document document;
        const auto world = document.publish(test::catalog_world(
            {level(home, 100, {stored_object("post", {10, 10, 0}), gone, stored_object("post", {12, 10, 0})})},
            {walkable("post", {1, 1}, {})}));
        product_outcome outcome;
        const auto channel = read_objects(*world.snapshot, outcome);
        REQUIRE(channel);
        REQUIRE(channel->objects.size() == 3);
        CHECK(channel->objects[0].placement.resolved);
        CHECK(channel->objects[2].placement.resolved);
        CHECK(channel->objects[2].object_slot == 2);

        const auto& row = channel->objects[1];
        CHECK_FALSE(row.placement.resolved);
        CHECK(row.object_slot == 1);
        CHECK(row.object_id == gone.id);
        CHECK((trace::text_of(channel->text_utf16le, row.archetype_key) == channel_text(little_endian(u"gone"))));
        CHECK(row.anchor_tile.x == -5);
        CHECK(row.anchor_tile.z == 70);
        CHECK(row.raw_rotation == -6);
    }

    TEST_CASE("AFailedReadLeavesNoObjects") {
        test::product_document document;
        auto input = test::catalog_world({level(home, 100, {stored_object("post", {10, 10, 0})})},
                                         {walkable("post", {1, 1}, {})});
        input.residents.front().planes.front().heights.emplace(1, std::int16_t{0});
        product_outcome heights, objects;
        CHECK_FALSE(read_objects(*document.publish(input).snapshot, heights));
        CHECK(heights.field == KHAOZ_TILES_OUTCOME_FIELD_HEIGHTS);

        input.residents.front().objects.insert(input.residents.front().objects.begin(), std::nullopt);
        CHECK_FALSE(read_objects(*document.publish(input).snapshot, objects));
        CHECK(objects.field == KHAOZ_TILES_OUTCOME_FIELD_OBJECTS);
        CHECK(objects.index == 0U);
    }

    TEST_CASE("AResidentThatKeepsItsSourceIsNotUnloaded") {
        constexpr region_coord other{-1, 2};
        test::filed_world world({home, other});
        world.install(home);
        const auto snapshot = world.owner.lease_current();
        REQUIRE(snapshot->find(tile_key(source_kind, home)));
        const auto described = build_world_description(product_view_of(*snapshot, product_need::world), 7);
        REQUIRE(described);
        CHECK(std::ranges::equal(described->resident, std::array{home}));
        CHECK(std::ranges::equal(described->known_unloaded, std::array{other}));
    }

    TEST_CASE("AChannelOwnsItsRowsAndNoVersion") {
        std::weak_ptr<const version> world;
        std::shared_ptr<const objects_channel> objects;
        std::shared_ptr<const archetypes_channel> archetypes;
        std::shared_ptr<const world_description> described;
        {
            const std::u16string bridge{u'\x6865'};
            auto wooden = walkable("post", {1, 1}, {});
            wooden.tags = manifest_text_rows{std::string("wood")};
            const auto input =
                test::catalog_world({level(home, 100,
                                           {stored_object("post", {5, 5, 0}), stored_object(bridge, {6, 5, 0}),
                                            stored_object("post", {7, 5, 0})})},
                                    {walkable(bridge, {1, 1}, {}), wooden});
            test::product_document document;
            const auto published = document.publish(input);
            world = published.snapshot;
            product_outcome outcome;
            objects = read_objects(*published.snapshot, outcome);
            archetypes = build_archetypes_channel(product_view_of(*published.snapshot, product_need::catalog), 7);
            described = build_world_description(product_view_of(*published.snapshot, product_need::world), 7);
        }
        CHECK(world.expired());
        const channel_text post(little_endian(u"post")), bridge(little_endian(u"\x6865"));
        REQUIRE(objects);
        CHECK(objects->generation == 7);
        REQUIRE(objects->objects.size() == 3);
        const auto key_of = [&](std::size_t row) {
            return trace::text_of(objects->text_utf16le, objects->objects[row].archetype_key);
        };
        CHECK((key_of(0) == post));
        CHECK((key_of(1) == bridge));
        CHECK((key_of(2) == post));

        REQUIRE(archetypes);
        CHECK(archetypes->generation == 7);
        REQUIRE(archetypes->archetypes.size() == 2);
        CHECK((trace::text_of(archetypes->text_utf16le, archetypes->archetypes[0].key) == post));
        CHECK((trace::text_of(archetypes->text_utf16le, archetypes->archetypes[1].key) == bridge));
        REQUIRE(archetypes->tags.size() == 1);
        CHECK((trace::text_of(archetypes->text_utf16le, archetypes->tags.front()) ==
               channel_text(little_endian(u"wood"))));

        REQUIRE(described);
        CHECK(described->generation == 7);
        CHECK(std::ranges::equal(described->resident, std::array{home}));
        CHECK(described->known_unloaded.empty());
    }
}
