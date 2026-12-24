#include "worlddata/tiles/reach_channel.hpp"
#include "worlddata/tiles/walk_channel.hpp"

#include "common/fp_scope.hpp"
#include "doctest_shared_ptr.hpp"
#include "tiles_channel_frames.hpp"
#include "tiles_format_replay.hpp"
#include "tiles_inventory.hpp"
#include "tiles_manifest_frame.hpp"
#include "tiles_product_fixture.hpp"
#include "tiles_walk_fixture.hpp"
#include "tiles_world_replay.hpp"
#include "worlddata/tiles/byte_codec.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <memory>
#include <optional>
#include <ostream>
#include <span>
#include <string>
#include <string_view>
#include <vector>

#include <doctest/doctest.h>

namespace khaoz::worlddata::tiles::trace {
namespace {

constexpr std::uint32_t build_walk = 5, build_reach = 6;

std::uint8_t flag(bool value) { return value ? 1 : 0; }

using source_names = std::array<std::string_view, 5>;

template <class Visit>
void source_fields(const surface_source& source, std::uint32_t first, const source_names& names, const Visit& visit) {
    visit(first, field_type::i32, names[0], source.region.rx);
    visit(first + 1, field_type::i32, names[1], source.region.rz);
    visit(first + 2, field_type::i32, names[2], source.plane);
    visit(first + 3, field_type::u32, names[3], source.object_slot);
    visit(first + 4, field_type::u32, names[4], source.surface_slot);
}

template <class Visit> void deck_fields(const walk_descriptor& row, const row_text& key, const Visit& visit) {
    source_fields(row.source, 100,
                  {"source.rx", "source.rz", "source.plane", "source.object_slot", "source.surface_slot"}, visit);
    visit(105, field_type::i64, "object_id", row.object_id);
    visit(106, field_type::raw_utf16le, "archetype_key", key);
    visit(107, field_type::i32, "anchor_tile.x", row.anchor_tile.x);
    visit(108, field_type::i32, "anchor_tile.z", row.anchor_tile.z);
    visit(109, field_type::i32, "anchor_tile.plane", row.anchor_tile.plane);
    visit(110, field_type::i32, "rotated_size_x", row.rotated_size_x);
    visit(111, field_type::i32, "rotated_size_z", row.rotated_size_z);
    visit(112, field_type::f32, "mesh_min_x", row.mesh_min_x);
    visit(113, field_type::f32, "mesh_max_x", row.mesh_max_x);
    visit(114, field_type::f32, "mesh_min_z", row.mesh_min_z);
    visit(115, field_type::f32, "mesh_max_z", row.mesh_max_z);
    visit(116, field_type::f32, "anchor_local_x", row.anchor_local_x);
    visit(117, field_type::f32, "anchor_local_z", row.anchor_local_z);
    visit(118, field_type::f32, "legacy_world_x", row.legacy_world_x);
    visit(119, field_type::f32, "legacy_world_z", row.legacy_world_z);
    visit(120, field_type::f32, "anchor_y", row.anchor_y);
    visit(121, field_type::f32, "local_height", row.local_height);
    visit(122, field_type::f32, "top_y", row.top_y);
    visit(123, field_type::f32, "cos_yaw", row.cos_yaw);
    visit(124, field_type::f32, "sin_yaw", row.sin_yaw);
    visit(125, field_type::boolean, "roof", flag(row.roof));
    visit(126, field_type::boolean, "valid", flag(row.valid));
}

row_text decoded(std::span<const std::uint8_t> text, const text_range& range) {
    if (!range.present)
        return std::nullopt;
    return copy_bytes(std::as_bytes(text.subspan(range.offset_bytes, range.length_bytes)));
}

struct channel_query {
    std::uint32_t answer;
    region_coord region;
    std::int32_t plane;
};

template <class Channel, class Build>
std::shared_ptr<const Channel> built(const version& world, const channel_query& query, Build build) {
    const auto view = product_view_of(world, product_need::catalog);
    product_outcome outcome;
    auto channel = build(view, world.generation(), query.region, query.plane, outcome);
    REQUIRE_FALSE(outcome.failed());
    REQUIRE((channel != nullptr));
    CHECK(channel->generation == world.generation());
    return channel;
}

/// The row count comes first and every row follows in full.
template <class Rows, class Fields>
void add_rows(manifest_frame& frame, text_table& table, std::uint32_t answer, const Rows& rows, Fields fields) {
    for (const auto& row : rows) {
        fields(row, field_frame{frame});
        table.add([&](const auto& visit) {
            visit(0, field_type::u32, "answer", answer);
            fields(row, visit);
        });
    }
}

void add_count(manifest_frame& frame, std::size_t count) {
    frame.number(1, field_type::u32, std::optional(static_cast<std::uint32_t>(count)));
}

void walk_answer(const fp::FpScope& scope, const version& world, const channel_query& query, manifest_frame& frame,
                 text_table& table) {
    const auto channel =
        built<walk_channel>(world, query, [&](auto&&... asked) { return build_walk_channel(scope, asked...); });
    add_count(frame, channel->surfaces.size());
    frame.signed_word(4, channel->origin.x);
    frame.signed_word(5, channel->origin.z);
    frame.number(6, field_type::f32, std::optional(channel->origin.metres_per_tile));
    add_rows(frame, table, query.answer, channel->surfaces, [&](const walk_descriptor& row, const auto& visit) {
        deck_fields(row, decoded(channel->text_utf16le, row.archetype_key), visit);
    });
}

void reach_answer(const fp::FpScope& scope, const version& world, const channel_query& query, manifest_frame& frame,
                  text_table& table) {
    const auto channel =
        built<reach_channel>(world, query, [&](auto&&... asked) { return build_reach_channel(scope, asked...); });
    add_count(frame, channel->sources.size());
    add_rows(frame, table, query.answer, channel->sources, [](const surface_source& source, const auto& visit) {
        source_fields(source, 130, {"rx", "rz", "plane", "object_slot", "surface_slot"}, visit);
    });
}

} // namespace

void replay_walk_channels(const tile_command& step, row_sink& sink) {
    row_reader input(step.input.payload);
    const auto operation = input.word();
    REQUIRE((operation == build_walk || operation == build_reach));
    REQUIRE(inventory_member(step.entry, "operation").string() ==
            (operation == build_walk ? "build-walk" : "build-reach"));

    test::product_document document;
    std::vector<std::shared_ptr<const version>> worlds(input.count(ground_world_bytes + 4));
    for (auto& world : worlds)
        world = document.publish(read_walk_world(input)).snapshot;
    manifest_frame frame;
    text_table table(step.input.step, operation == build_walk ? "surfaces" : "sources");
    std::uint32_t answer = 0;
    for (const auto& world : worlds)
        for (row_reader queries(input.remaining()); !queries.remaining().empty(); ++answer) {
            const auto rx = integer(queries), rz = integer(queries), plane = integer(queries);
            (operation == build_walk ? walk_answer : reach_answer)(step.scope, *world, {answer, {rx, rz}, plane}, frame,
                                                                   table);
        }
    sink.append(step, frame.encode(step.input.step));
}

} // namespace khaoz::worlddata::tiles::trace

namespace {
using namespace khaoz::worlddata::tiles;
namespace test = khaoz::test;
using namespace test::walk;
using khaoz::worlddata::version;
using test::catalog_world;
using test::stored_object;

constexpr region_coord home{0, 0};

struct channel_read {
    std::shared_ptr<const walk_channel> walk;
    std::shared_ptr<const reach_channel> reach;
    product_outcome walk_outcome, reach_outcome;
};

channel_read read_channels(const version& world, region_coord region) {
    const khaoz::fp::FpScope scope;
    const auto view = product_view_of(world, product_need::catalog);
    channel_read read;
    read.walk = build_walk_channel(scope, view, 7, region, 0, read.walk_outcome);
    read.reach = build_reach_channel(scope, view, 7, region, 0, read.reach_outcome);
    return read;
}

bool lists(const channel_read& read, const std::vector<surface_source>& wanted) {
    return read.reach && std::ranges::equal(read.reach->sources, wanted);
}

} // namespace

TEST_SUITE("tiles_walk_channels") {
    TEST_CASE("ADeckBelongsToItsSourceAndIsReachedFromNextDoor") {
        constexpr region_coord east{1, 0};
        test::product_document document;
        const auto world = document.publish(
            catalog_world({level(home, 100, {stored_object("pier", {62, 5, 0})}),
                           level(east, 300, {stored_object("post", {70, 5, 0})})},
                          {walkable("pier", {2, 1}, slots{std::nullopt, catalog_surface{1.0F, -6.0F, 6.0F, {}, {}}}),
                           walkable("post", {1, 1}, slots{deck(0.5F)})}));
        const auto here = read_channels(*world.snapshot, home), there = read_channels(*world.snapshot, east);
        REQUIRE(here.walk);
        REQUIRE(there.walk);

        constexpr surface_source overhang{home, 0, 0, 1}, post{east, 0, 0, 0};
        CHECK(lists(here, {overhang}));
        CHECK(lists(there, {overhang, post}));
        const auto places = [](const walk_channel& channel, const surface_source& source) {
            return std::ranges::any_of(channel.surfaces,
                                       [&](const auto& row) { return row.valid && row.source == source; });
        };
        CHECK(places(*here.walk, overhang));
        CHECK_FALSE(places(*there.walk, overhang));
        CHECK(places(*there.walk, post));
    }

    TEST_CASE("AWideDeckIsFoundFromFarAway") {
        // Its west end lies 7.5 tiles past the region, and its anchor more than 4,096 tiles from it.
        constexpr region_coord source{78, 0};
        test::product_document document;
        const auto world = document.publish(
            catalog_world({test::empty_region(home), level(source, 0, {stored_object("deck", {4992, 10, 0})})},
                          {walkable("deck", {1, 1}, slots{catalog_surface{0.5F, -5000.0F, 0.0F, -0.5F, 0.5F}})}));
        CHECK(lists(read_channels(*world.snapshot, home), {surface_source{source, 0, 0, 0}}));
    }

    TEST_CASE("AFailedReadLeavesNoChannel") {
        test::product_document document;
        auto input = catalog_world({level(home, 100, {stored_object("post", {10, 10, 0})})},
                                   {walkable("post", {1, 1}, slots{deck(0.5F)})});
        input.residents.front().planes.front().heights.emplace(1, std::int16_t{0});
        // The check of a request lets Reach pass over short heights, so only Walk may read one.
        const auto low = read_channels(*document.publish(input).snapshot, home);
        CHECK_FALSE(low.walk);
        CHECK(low.walk_outcome.field == KHAOZ_TILES_OUTCOME_FIELD_HEIGHTS);
        CHECK(lists(low, {surface_source{home, 0, 0, 0}}));

        input.residents.front().objects.insert(input.residents.front().objects.begin(), std::nullopt);
        const auto holed = read_channels(*document.publish(input).snapshot, home);
        CHECK_FALSE(holed.walk);
        CHECK_FALSE(holed.reach);
        for (const auto& outcome : {holed.walk_outcome, holed.reach_outcome}) {
            CHECK(outcome.kind == KHAOZ_TILES_OUTCOME_NULL_REFERENCE);
            CHECK(outcome.field == KHAOZ_TILES_OUTCOME_FIELD_OBJECTS);
            CHECK(outcome.index == 0U);
        }
    }

    TEST_CASE("AChannelOwnsItsRowsAndItsText") {
        std::weak_ptr<const version> world;
        channel_read read;
        {
            const std::u16string bridge{u'\x6865'};
            test::product_document document;
            const auto published = document.publish(
                catalog_world({level(home, 100,
                                     {stored_object("post", {5, 5, 0}), stored_object(bridge, {6, 5, 0}),
                                      stored_object("post", {7, 5, 0})})},
                              {walkable("post", {1, 1}, slots{deck(0.5F), std::nullopt}),
                               walkable(bridge, {1, 1}, slots{deck(1.0F)})}));
            world = published.snapshot;
            read = read_channels(*published.snapshot, home);
        }
        CHECK(world.expired());
        REQUIRE(read.walk);
        REQUIRE(read.reach);
        CHECK(read.walk->generation == 7);
        CHECK(read.reach->generation == 7);
        CHECK(lists(read, {{home, 0, 0, 0}, {home, 0, 1, 0}, {home, 0, 2, 0}}));
        REQUIRE(read.walk->surfaces.size() == 5);
        const std::string post{"p\0o\0s\0t\0", 8}, bridge{"\x65\x68", 2};
        const std::array keys{post, post, bridge, post, post};
        for (std::size_t i = 0; i < keys.size(); ++i) {
            CAPTURE(i);
            const auto& range = read.walk->surfaces[i].archetype_key;
            CHECK(range.offset_bytes % 2 == 0);
            CHECK(range.length_bytes % 2 == 0);
            REQUIRE(std::size_t{range.offset_bytes} + range.length_bytes <= read.walk->text_utf16le.size());
            CHECK((trace::decoded(read.walk->text_utf16le, range) == trace::row_text(keys.at(i))));
        }
    }
}
