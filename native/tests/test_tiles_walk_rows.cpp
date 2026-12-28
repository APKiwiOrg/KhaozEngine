#include "worlddata/tiles/walk_rows.hpp"

#include "common/fp_scope.hpp"
#include "fp_test_environment.hpp"
#include "khaoz/khaoz_tiles.h"
#include "tiles_format_replay.hpp"
#include "tiles_inventory.hpp"
#include "tiles_manifest_frame.hpp"
#include "tiles_outcome_rows.hpp"
#include "tiles_product_fixture.hpp"
#include "tiles_walk_fixture.hpp"
#include "tiles_world_replay.hpp"
#include "worlddata/tiles/admission.hpp"
#include "worlddata/tiles/ground_lattice.hpp"
#include "worldstore_checks.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <optional>
#include <ostream>
#include <set>
#include <span>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

#include <doctest/doctest.h>

namespace khaoz::worlddata::tiles {
namespace {

/// The metres and axes of a row, which an invalid one leaves clear.
std::array<float, 13> values_of(const walk_descriptor& row) noexcept {
    return {row.mesh_min_x,     row.mesh_max_x,     row.mesh_min_z,     row.mesh_max_z, row.anchor_local_x,
            row.anchor_local_z, row.legacy_world_x, row.legacy_world_z, row.anchor_y,   row.local_height,
            row.top_y,          row.cos_yaw,        row.sin_yaw};
}

/// The rows of a region, with a count that has to agree with them.
walk_product counted_rows(const fp::FpScope& scope, const version& world, region_coord region, std::int32_t plane,
                          product_outcome& outcome) {
    auto product = build_walk_rows(scope, world, region, plane, outcome);
    walk_sizes sizes;
    product_outcome counted;
    count_walk_rows(scope, world, region, plane, sizes, counted);
    CHECK((counted == outcome));
    CHECK((outcome.failed() ||
           (sizes.surfaces == product.surfaces.size() && sizes.text_bytes == product.text_utf16le.size())));
    return product;
}

} // namespace
} // namespace khaoz::worlddata::tiles

namespace khaoz::worlddata::tiles::trace {
namespace {

void add_row(manifest_frame& rows, const walk_descriptor& row, std::span<const std::uint8_t> text) {
    rows.signed_word(3, row.source.region.rx);
    rows.signed_word(4, row.source.region.rz);
    rows.signed_word(5, row.source.plane);
    rows.number(6, field_type::u32, std::optional(row.source.object_slot));
    rows.number(7, field_type::u32, std::optional(row.source.surface_slot));
    rows.number(8, field_type::i64, std::optional(row.object_id));
    const auto key = text.subspan(row.archetype_key.offset_bytes, row.archetype_key.length_bytes);
    rows.units(9, row.archetype_key.present ? std::optional(copy_bytes(std::as_bytes(key))) : std::nullopt);
    rows.signed_word(10, row.anchor_tile.x);
    rows.signed_word(11, row.anchor_tile.z);
    rows.signed_word(12, row.anchor_tile.plane);
    rows.signed_word(13, row.rotated_size_x);
    rows.signed_word(14, row.rotated_size_z);
    rows.present_row(15, row.valid);
    std::uint32_t id = 16;
    for (const float value : values_of(row))
        rows.number(id++, field_type::f32, row.valid ? std::optional(value) : std::nullopt);
    rows.number(id, field_type::boolean,
                row.valid ? std::optional(static_cast<std::uint8_t>(row.roof ? 1 : 0)) : std::nullopt);
}

void walk_rows(const fp::FpScope& scope, const version& world, row_reader& input, manifest_frame& rows) {
    if (input.word() != 0)
        return rows.signed_word(1, walk_reach(scope, world));
    const auto rx = integer(input), rz = integer(input), plane = integer(input);
    product_outcome outcome;
    const auto product = counted_rows(scope, world, {rx, rz}, plane, outcome);
    if (add_failure(rows, outcome))
        return;
    rows.number(2, field_type::u32, std::optional(static_cast<std::uint32_t>(product.surfaces.size())));
    for (const auto& row : product.surfaces)
        add_row(rows, row, product.text_utf16le);
}

} // namespace

void replay_walk_rows(const tile_command& step, row_sink& sink) {
    row_reader input(step.input.payload);
    REQUIRE(input.word() == 1);
    REQUIRE(inventory_member(step.entry, "operation").string() == "read-walk-surfaces");
    replay_worlds(step, input, {ground_world_bytes + 4, read_walk_world, walk_rows}, sink);
}

} // namespace khaoz::worlddata::tiles::trace

namespace {
using namespace khaoz::worlddata::tiles;
using khaoz::worlddata::block_key;
namespace test = khaoz::test;
using namespace test::walk;
using test::absent;
using test::all_zero;
using test::catalog_world;
using test::place_in;
using test::stored_object;

constexpr float infinite = std::numeric_limits<float>::infinity(),
                not_a_number = std::numeric_limits<float>::quiet_NaN();

/// Its first two extents are out of order.
catalog_surface reversed() { return {1.0F, 1.0F, -1.0F, {}, {}}; }

struct walk_answer {
    walk_product product;
    product_outcome outcome;
};

walk_answer walk(const test::product_publication& world, region_coord region, std::int32_t plane = 0) {
    const khaoz::fp::FpScope scope;
    walk_answer answer;
    answer.product = counted_rows(scope, *world.snapshot, region, plane, answer.outcome);
    return answer;
}

std::vector<surface_source> sources_of(const walk_product& product) {
    std::vector<surface_source> sources;
    sources.reserve(product.surfaces.size());
    for (const auto& row : product.surfaces)
        sources.push_back(row.source);
    return sources;
}

std::vector<bool> validity_of(const walk_product& product) {
    std::vector<bool> valid;
    valid.reserve(product.surfaces.size());
    for (const auto& row : product.surfaces)
        valid.push_back(row.valid);
    return valid;
}

std::u16string text_of(const walk_product& product, const text_range& range) {
    std::u16string units;
    for (std::size_t at = range.offset_bytes; at < std::size_t{range.offset_bytes} + range.length_bytes; at += 2)
        units.push_back(static_cast<char16_t>(unsigned{product.text_utf16le.at(at)} |
                                              (unsigned{product.text_utf16le.at(at + 1)} << 8U)));
    return units;
}

/// Whether a row holds only what an invalid one defines.
bool is_bare(const walk_descriptor& row) {
    return all_zero(values_of(row)) && !row.roof && !row.valid && row.archetype_key.present &&
           row.rotated_size_x != 0 && row.rotated_size_z != 0;
}

constexpr region_coord home{0, 0};

/// One object with one deck in the home region.
test::product_input one_deck_world() {
    return catalog_world({level(home, 100, {stored_object("post", {5, 6, 0}, 1)})},
                         {walkable("post", {1, 1}, slots{deck(0.5F)})});
}

struct walk_call {
    static constexpr std::uint32_t row_room = 1, text_room = 8;
    static constexpr std::size_t context = 0, buffers = 64, rows = 128, text = 256, counts = 320, outcome = 384,
                                 refusal = 448, bytes = 512;
    static constexpr std::array sizes{sizeof(khaoz_tiles_walk_counts), sizeof(khaoz_tiles_product_outcome),
                                      sizeof(khaoz_tiles_refusal)};

    std::string_view name;
    std::array<std::size_t, 3> records{counts, outcome, refusal};
    std::array<bool, 3> clears{true, true, true};
    std::size_t rows_place = rows, text_place = text, context_place = context, buffers_place = buffers;

    [[nodiscard]] khaoz_status call(khaoz_worldstore_token lease, test::arena& storage) const {
        return khaoz_tiles_read_walk_rows(lease, place_in<khaoz_tiles_read_context>(storage, context_place), {0, 0}, 0,
                                          place_in<khaoz_tiles_walk_buffers>(storage, buffers_place),
                                          place_in<khaoz_tiles_walk_counts>(storage, records[0]),
                                          place_in<khaoz_tiles_product_outcome>(storage, records[1]),
                                          place_in<khaoz_tiles_refusal>(storage, records[2]));
    }
};

struct walk_room {
    std::uint32_t rows, text;
};

struct walk_read {
    khaoz_status status;
    std::vector<khaoz_tiles_walk_row> rows;
    std::vector<std::uint8_t> text;
    khaoz_tiles_walk_counts counts;
    khaoz_tiles_product_outcome outcome;
    khaoz_tiles_refusal refusal;

    /// Whether both arrays still hold their canaries after the given number of elements.
    [[nodiscard]] bool untouched(walk_room filled = {0, 0}) const {
        const auto canary = [](std::byte value) { return value == std::byte{test::canary}; };
        return std::ranges::all_of(std::as_bytes(std::span(rows).subspan(filled.rows)), canary) &&
               std::ranges::all_of(std::as_bytes(std::span(text).subspan(filled.text)), canary);
    }
};

walk_read read_walk(khaoz_worldstore_token lease, const khaoz_tiles_read_context& context, region_coord region,
                    walk_room room) {
    walk_read read;
    read.rows.resize(room.rows);
    read.text.resize(room.text, static_cast<std::uint8_t>(test::canary));
    for (auto& row : read.rows)
        test::dirty(row);
    test::dirty(read.counts, read.outcome, read.refusal);
    const khaoz_tiles_walk_buffers buffers{read.rows.data(), read.text.data(), room.rows, room.text};
    read.status = test::with_hostile_fp([&] {
        return khaoz_tiles_read_walk_rows(lease, &context, {region.rx, region.rz}, 0, &buffers, &read.counts,
                                          &read.outcome, &read.refusal);
    });
    return read;
}

} // namespace

TEST_SUITE("tiles_walk_rows") {
    TEST_CASE("OverhangBelongsToItsOriginalSlot") {
        constexpr region_coord east{1, 0};
        auto pier =
            walkable("pier", {2, 1}, slots{std::nullopt, reversed(), catalog_surface{1.0F, -6.0F, 6.0F, {}, {}}});
        pier.is_roof = true;
        const auto post = walkable("post", {1, 1}, slots{deck(0.5F)});
        test::product_document document;
        const auto world = document.publish(
            catalog_world({level(home, 100, {stored_object("post", {5, 5, 0}), stored_object("pier", {62, 5, 0})}),
                           level(east, 300, {stored_object("post", {70, 5, 0})})},
                          {pier, post}));

        const auto here = walk(world, home), there = walk(world, east);
        REQUIRE_FALSE((here.outcome.failed() || there.outcome.failed()));
        const auto& rows = here.product.surfaces;
        REQUIRE(!rows.empty());
        CHECK((rows.front().valid && rows.front().source == surface_source{home, 0, 0, 0}));
        CHECK((rows.front().anchor_local_x == 5.5F && rows.front().top_y == 1.5F));

        // The deck runs four and a half tiles into the next region, which still lists only its own post.
        const surface_source overhang{home, 0, 1, 2};
        CHECK((sources_of(here.product) == std::vector{surface_source{home, 0, 0, 0}, surface_source{home, 0, 1, 0},
                                                       surface_source{home, 0, 1, 1}, overhang}));
        REQUIRE((validity_of(here.product) == std::vector{true, false, false, true}));
        CHECK((sources_of(there.product) == std::vector{surface_source{east, 0, 0, 0}}));
        const auto& last = rows.back();
        CHECK((last.object_id == -9 && last.roof && last.anchor_tile.x == 62 && last.rotated_size_x == 2));
        CHECK((last.mesh_min_x == -6.0F && last.mesh_max_x == 6.0F && last.mesh_max_z == 0.5F));
        CHECK((last.anchor_local_x == 63.0F && last.anchor_local_z == -5.5F && last.top_y == 2.0F));
        for (const auto& row : std::span(rows).subspan(1, 2))
            CHECK((is_bare(row) && row.object_id == -9 && text_of(here.product, row.archetype_key) == u"pier"));
    }

    TEST_CASE("ExtentsComeFromTheUnturnedFootprint") {
        struct extents_case {
            std::optional<float> min_x, max_x, min_z, max_z;
            bool valid;
            std::array<float, 4> extents;
        };
        constexpr std::array cases{
            extents_case{{}, {}, {}, {}, true, {-3.0F, 3.0F, -1.0F, 1.0F}},
            extents_case{-0.5F, {}, {}, -0.25F, true, {-0.5F, 3.0F, -1.0F, -0.25F}},
            extents_case{{}, 9.0F, 0.5F, {}, true, {-3.0F, 9.0F, 0.5F, 1.0F}},
            extents_case{0.5F, 0.5F, {}, {}, true, {0.5F, 0.5F, -1.0F, 1.0F}},
            extents_case{-infinite, infinite, 1.0F, {}, true, {-infinite, infinite, 1.0F, 1.0F}},
            extents_case{3.5F, {}, {}, {}, false, {}},
            extents_case{{}, {}, {}, -1.5F, false, {}},
            extents_case{{}, not_a_number, {}, {}, false, {}},
            extents_case{{}, {}, not_a_number, {}, false, {}},
        };
        slots surfaces;
        for (const auto& [min_x, max_x, min_z, max_z, valid, extents] : cases)
            surfaces.emplace_back(catalog_surface{0.25F, min_x, max_x, min_z, max_z});
        std::vector<region_object> objects;
        for (const std::int32_t rotation : {0, 1, 2, -1})
            objects.emplace_back(stored_object("span", {20, 20, 0}, rotation));
        auto input = catalog_world({level(home, 100, std::move(objects))}, {walkable("span", {3, 1}, surfaces)});
        input.header.tile_size = 2.0F;
        test::product_document document;
        const auto found = walk(document.publish(input), home);
        REQUIRE(found.product.surfaces.size() == 4 * cases.size());
        for (std::size_t i = 0; i < found.product.surfaces.size(); ++i) {
            const auto& row = found.product.surfaces.at(i);
            const auto& wanted = cases.at(i % cases.size());
            CAPTURE(i);
            CHECK(row.valid == wanted.valid);
            CHECK((std::array{row.mesh_min_x, row.mesh_max_x, row.mesh_min_z, row.mesh_max_z} == wanted.extents));
            CHECK(row.rotated_size_x == (i / cases.size() % 2 == 0 ? 3 : 1));
            CHECK((wanted.valid || is_bare(row)));
        }
    }

    TEST_CASE("OnlyAValidSlotReadsAHeight") {
        constexpr region_coord bare{0, 0}, broken{2, 0}, holed{4, 0};
        const auto lowland = [](region_coord coord, std::vector<region_object> objects) {
            auto body = level(coord, 100, std::move(objects), 2);
            // The last height is the north east corner of tile (0, 0).
            body.planes.front().heights.emplace(66, std::int16_t{100});
            return body;
        };
        const auto flat = walkable("flat", {1, 1}, slots{std::nullopt, reversed()});
        const auto post = walkable("post", {1, 1}, slots{std::nullopt, deck(0.5F)});
        auto input =
            catalog_world({lowland(bare, {stored_object("flat", {1, 0, 0})}),
                           lowland(broken, {stored_object("post", {128, 0, 0}), stored_object("post", {129, 0, 0})}),
                           lowland(holed, {stored_object("flat", {257, 0, 0}), test::unresolved_object(),
                                           stored_object("post", {257, 0, 0})})},
                          {flat, post});
        test::product_document document;
        const auto world = document.publish_drafted(input);
        const auto is_empty = [](const walk_product& product) {
            return product.surfaces.empty() && product.text_utf16le.empty();
        };

        const auto unread = walk(world, bare);
        CHECK_FALSE(unread.outcome.failed());
        CHECK((validity_of(unread.product) == std::vector{false, false}));

        const auto short_heights = walk(world, broken);
        CHECK((short_heights.outcome == product_outcome{KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE,
                                                        KHAOZ_TILES_PARAMETER_NONE, KHAOZ_TILES_OUTCOME_FIELD_HEIGHTS,
                                                        broken, 0, 66}));
        CHECK(is_empty(short_heights.product));
        // The managed queries give up on the plane, and on a catalog without a surface, before they read an object.
        const auto finds_nothing = [&](const test::product_publication& asked, region_coord region,
                                       std::int32_t plane) {
            CAPTURE(plane);
            const auto found = walk(asked, region, plane);
            CHECK((!found.outcome.failed() && is_empty(found.product)));
        };
        finds_nothing(world, holed, 2);
        finds_nothing(world, holed, -1);
        finds_nothing(world, {9, 9}, 0);
        input.catalog.emplace().archetypes = {walkable("flat", {1, 1}, std::nullopt),
                                              walkable("post", {1, 1}, slots{})};
        finds_nothing(document.publish_drafted(input), holed, 0);
    }

    TEST_CASE("TapsNameEveryRegionAnAnchorHeightLooksIn") {
        constexpr region_coord southwest{-1, -1};
        const auto post = [](tile_coord tile) { return stored_object("post", tile); };
        test::product_document document;
        // The western corners of tile 0 10 lie on the seam, where the region itself answers before the one to the west.
        const auto world =
            document.publish(catalog_world({level(home, 100, {post({10, 10, 0}), post({0, 10, 0})}),
                                            level(southwest, 100, {post({63, 63, 0}), post({-30, -30, 0})})},
                                           {walkable("post", {1, 1}, slots{deck(0.5F)})}));
        const auto looked_in = [&](region_coord region) {
            const khaoz::fp::FpScope scope;
            const auto view = product_view_of(*world.snapshot, product_need::world);
            std::vector<region_coord> regions;
            for (const auto& row : walk(world, region).product.surfaces)
                add_bilinear_regions(scope, view, {row.legacy_world_x, row.legacy_world_z, 0}, regions);
            std::set<block_key> keys;
            for (const auto looked : regions)
                keys.insert(tile_key(region_kind, looked));
            return keys;
        };
        const auto keys = [](std::initializer_list<region_coord> regions) {
            std::set<block_key> named;
            for (const auto region : regions)
                named.insert(tile_key(region_kind, region));
            return named;
        };
        CHECK((looked_in(home) == keys({home})));
        // The three missing neighbours of the corner decide its heights as much as the region that answers.
        CHECK((looked_in(southwest) == keys({southwest, home, {0, 1}, {1, 0}, {1, 1}})));
    }

    TEST_CASE("KeysAreLiteralUnitsListedOnce") {
        const std::u16string lone{u'\xd800', u'a'};
        auto post = walkable("post", {1, 1}, slots{deck(0.5F), std::nullopt});
        post.id = std::string("renamed");
        test::product_document document;
        const auto found = walk(
            document.publish(catalog_world({level(home, 100,
                                                  {stored_object(lone, {5, 5, 0}), stored_object("post", {6, 5, 0}),
                                                   stored_object(lone, {7, 5, 0}), stored_object("post", {8, 5, 0})})},
                                           {post, walkable(lone, {1, 1}, slots{deck(1.0F)})})),
            home);
        REQUIRE(found.product.surfaces.size() == 6);
        CHECK((found.product.text_utf16le ==
               std::vector<std::uint8_t>{0x00, 0xd8, 0x61, 0x00, 'p', 0, 'o', 0, 's', 0, 't', 0}));
        const std::array<std::u16string_view, 6> keys{lone, u"post", u"post", lone, u"post", u"post"};
        for (std::size_t i = 0; i < keys.size(); ++i) {
            CAPTURE(i);
            const auto& range = found.product.surfaces.at(i).archetype_key;
            CHECK((range.present && text_of(found.product, range) == keys.at(i)));
        }
    }

    TEST_CASE("ReachFollowsTheWholeCatalogAndTheManagedMaximum") {
        struct reach_case {
            std::string_view name;
            float tile_size;
            std::vector<catalog_archetype> archetypes;
            std::int32_t reach;
        };
        const auto one = [](catalog_surface surface) { return std::vector{walkable("post", {1, 1}, slots{surface})}; };
        const auto line = [](float min_x, float max_x) { return catalog_surface{0.0F, min_x, max_x, 0.0F, 0.0F}; };
        const std::vector<reach_case> cases{
            {"no archetype", 1.0F, {}, -1},
            {"no surface", 1.0F, {walkable("a", {9, 9}, std::nullopt), walkable("b", {9, 9}, slots{})}, -1},
            {"null slots add their side", 1.0F, {walkable("a", {5, 2}, slots{std::nullopt})}, 6},
            {"default extents", 1.0F, {walkable("a", {3, 1}, slots{deck(1.0F)})}, 6},
            {"default extents on wide tiles", 2.0F, {walkable("a", {3, 1}, slots{deck(1.0F)})}, 6},
            {"side and radius of different archetypes",
             1.0F,
             {walkable("a", {2, 7}, slots{std::nullopt}), walkable("b", {1, 1}, slots{line(0.0F, 5.5F)})},
             14},
            {"reversed extents", 1.0F, one(line(4.0F, -4.0F)), 6},
            {"the west extent", 1.0F, one(line(-4.0F, 0.0F)), 6},
            {"NaN extent", 1.0F, one({0.0F, not_a_number, 30.0F, {}, {}}), 2},
            {"NaN beside a finite slot",
             1.0F,
             {walkable("a", {1, 1}, slots{line(0.0F, 4.0F), line(not_a_number, 9.0F)})},
             6},
            {"infinite extent", 1.0F, one(line(0.0F, infinite)), 4096},
            {"below the limit", 1.0F, one(line(0.0F, 4093.0F)), 4095},
            {"past the limit", 1.0F, one(line(0.0F, 4094.5F)), 4096},
            {"quotient in double", 0.1F, one(line(0.0F, 0.3F)), 6},
            {"zero tile size", 0.0F, one(line(0.0F, 0.0F)), 4096},
            {"negative tile size", -1.0F, one(line(0.0F, 4.0F)), -2},
            {"tiny negative tile size", -1e-30F, one(line(0.0F, 4.0F)), std::numeric_limits<std::int32_t>::min()},
        };
        test::product_document document;
        const khaoz::fp::FpScope scope;
        for (const auto& [name, tile_size, archetypes, reach] : cases) {
            CAPTURE(name);
            auto input = catalog_world({level(home, 100, {})}, archetypes);
            input.header.tile_size = tile_size;
            CHECK(walk_reach(scope, *document.publish(input).snapshot) == reach);
        }
    }

    TEST_CASE("WalkExportFillsBothArraysOrNeither") {
        constexpr region_coord broken{4, 0};
        auto input = one_deck_world();
        auto& short_body = input.residents.emplace_back(level(broken, 100, {stored_object("post", {257, 0, 0})}));
        short_body.planes.front().heights.emplace(66, std::int16_t{100});
        test::product_document document;
        auto world = document.publish_drafted(input);
        auto context = world.context;
        const auto lease = world.lease.token;
        constexpr walk_room whole{1, 8};

        for (const auto room : {walk_room{0, 0}, walk_room{0, 8}, walk_room{1, 7}}) {
            CAPTURE(room.rows);
            CAPTURE(room.text);
            const auto read = read_walk(lease, context, home, room);
            CHECK(read.status == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
            CHECK((read.counts.rows_required == 1 && read.counts.text_required == 8));
            CHECK((read.counts.rows_written == 0 && read.counts.text_written == 0));
            CHECK((read.untouched() && all_zero(read.outcome) && all_zero(read.refusal)));
        }
        const auto wide = read_walk(lease, context, home, {2, 9});
        CHECK(wide.status == KHAOZ_OK);
        CHECK((wide.counts.rows_written == 1 && wide.counts.rows_required == 1));
        CHECK((wide.counts.text_written == 8 && wide.counts.text_required == 8));
        CHECK((wide.untouched(whole) && all_zero(wide.outcome) && all_zero(wide.refusal)));
        khaoz_tiles_walk_row wanted{};
        wanted.object_id = -9;
        wanted.archetype_key = {0, 8, 1, {}};
        wanted.anchor_tile = {5, 6, 0};
        wanted.rotated_size_x = wanted.rotated_size_z = 1;
        wanted.mesh_min_x = wanted.mesh_min_z = -0.5F;
        wanted.mesh_max_x = wanted.mesh_max_z = 0.5F;
        wanted.anchor_local_x = wanted.legacy_world_x = 5.5F;
        wanted.anchor_local_z = wanted.legacy_world_z = -6.5F;
        wanted.anchor_y = 1.0F;
        wanted.local_height = 0.5F;
        wanted.top_y = 1.5F;
        wanted.sin_yaw = -1.0F;
        wanted.valid = 1;
        CHECK(std::ranges::equal(std::as_bytes(std::span(wide.rows).first(1)), std::as_bytes(std::span(&wanted, 1))));
        CHECK((std::vector(wide.text.begin(), wide.text.begin() + 8) ==
               std::vector<std::uint8_t>{'p', 0, 'o', 0, 's', 0, 't', 0}));

        const auto absent_region = read_walk(lease, context, {9, 9}, {0, 0});
        CHECK(absent_region.status == KHAOZ_OK);
        CHECK((all_zero(absent_region.counts) && all_zero(absent_region.outcome) && all_zero(absent_region.refusal)));
        const auto failed = read_walk(lease, context, broken, whole);
        CHECK(failed.status == KHAOZ_OK);
        CHECK((failed.outcome.kind == KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE &&
               failed.outcome.field == KHAOZ_TILES_OUTCOME_FIELD_HEIGHTS && failed.outcome.rx == broken.rx));
        CHECK((failed.untouched() && all_zero(failed.counts) && all_zero(failed.refusal)));

        const auto refused = [&](khaoz_status status) {
            const auto read = read_walk(lease, context, home, whole);
            CHECK(read.status == status);
            CHECK((read.untouched() && all_zero(read.counts) && all_zero(read.outcome)));
            return read.refusal;
        };
        ++context.expected_binding;
        CHECK(refused(KHAOZ_OK).reason == KHAOZ_TILES_WRONG_BINDING);
        --context.expected_binding;
        ++context.expected_lineage;
        CHECK(refused(KHAOZ_OK).reason == KHAOZ_TILES_WRONG_LINEAGE);
        --context.expected_lineage;
        --context.byte_size;
        CHECK(all_zero(refused(KHAOZ_ERROR_INVALID_ARGUMENT)));
        ++context.byte_size;
        REQUIRE(world.lease.release() == KHAOZ_OK);
        CHECK(all_zero(refused(KHAOZ_ERROR_STALE_HANDLE)));
    }

    TEST_CASE("ACountTakesEverySlotAndEndsPast32Bits") {
        constexpr region_coord broken{4, 0};
        constexpr std::uint64_t most = std::numeric_limits<std::uint32_t>::max();
        constexpr std::size_t slot_count = 4000;
        slots surfaces(slot_count);
        for (std::size_t slot = 0; slot < slot_count; slot += 4)
            surfaces.at(slot) = slot % 8 == 0 ? deck(0.5F) : reversed();
        const auto pier = [](std::int32_t x) { return stored_object("pier", {x, 5, 0}); };
        auto short_body = level(broken, 100, {stored_object("pier", {256, 0, 0}), stored_object("pier", {257, 0, 0})});
        short_body.planes.front().heights.emplace(66, std::int16_t{100});
        test::product_document document;
        const auto world = document.publish_drafted(catalog_world(
            {level(home, 100, {pier(5), pier(9), stored_object("post", {5, 6, 0}), pier(13)}), std::move(short_body)},
            {walkable("pier", {1, 1}, surfaces), walkable("post", {1, 1}, slots{std::nullopt})}));

        constexpr std::uint64_t rows = 3 * slot_count + 1, text = 16;
        CHECK(walk(world, home).product.surfaces.size() == rows);
        const auto sized = read_walk(world.lease.token, world.context, home, {0, 0});
        CHECK(sized.status == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        CHECK((sized.counts.rows_required == rows && sized.counts.text_required == text));
        const auto unsized = read_walk(world.lease.token, world.context, broken, {0, 0});
        CHECK((unsized.status == KHAOZ_OK && all_zero(unsized.counts)));
        CHECK((unsized.outcome.kind == KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE &&
               unsized.outcome.field == KHAOZ_TILES_OUTCOME_FIELD_HEIGHTS && unsized.outcome.index == 66));

        struct count_case {
            std::string_view name;
            region_coord region;
            walk_sizes from, to;
        };
        constexpr std::array cases{
            count_case{"the last count that fits", home, {most - rows, 0}, {most, text}},
            count_case{"one row more", home, {most - rows + 1, 0}, {most + 1, text}},
            count_case{"rows end the count at the second slot", home, {most - 1, 0}, {most + 1, 8}},
            count_case{"text ends the count before a row", home, {0, most - 7}, {0, most + 1}},
            count_case{"an overflow before short heights", broken, {most, 0}, {most + 1, 8}},
        };
        for (const auto& [name, region, from, to] : cases) {
            CAPTURE(name);
            auto sizes = from;
            product_outcome outcome;
            count_walk_rows(khaoz::fp::FpScope{}, *world.snapshot, region, 0, sizes, outcome);
            CHECK_FALSE(outcome.failed());
            CHECK(sizes.surfaces == to.surfaces);
            CHECK(sizes.text_bytes == to.text_bytes);
        }
    }

    TEST_CASE("WalkExportLeavesSharedStorageAloneAndClearsTheRest") {
        using at = walk_call;
        constexpr std::size_t context_end = at::context + sizeof(khaoz_tiles_read_context),
                              buffers_end = at::buffers + sizeof(khaoz_tiles_walk_buffers),
                              rows_end = at::rows + sizeof(khaoz_tiles_walk_row), text_end = at::text + at::text_room;
        std::vector<walk_call> refused{
            {"outcome in the counts", {at::counts, at::counts + 8, at::refusal}, {false, false, true}},
            {"refusal in the outcome", {at::counts, at::outcome, at::outcome + 16}, {true, false, false}},
            {"counts in the refusal", {at::refusal + 40, at::outcome, at::refusal}, {false, true, false}},
            {"misaligned counts", {at::counts + 2, at::outcome, at::refusal}, {false, true, true}},
            {"misaligned outcome", {at::counts, at::outcome + 2, at::refusal}, {true, false, true}},
            {"misaligned refusal", {at::counts, at::outcome, at::refusal + 4}, {true, true, false}},
            {"no counts", {absent, at::outcome, at::refusal}, {false, true, true}},
            {"no outcome", {at::counts, absent, at::refusal}, {true, false, true}},
            {"no refusal", {at::counts, at::outcome, absent}, {true, true, false}},
        };
        const auto moved = [&](std::string_view name, auto change) {
            auto& tried = refused.emplace_back();
            tried.name = name;
            change(tried);
        };
        moved("rows in the context", [](at& tried) { tried.rows_place = at::context + 16; });
        moved("rows in the buffers", [](at& tried) { tried.rows_place = at::buffers + 16; });
        moved("misaligned rows", [](at& tried) { tried.rows_place = at::rows + 4; });
        moved("no rows", [](at& tried) { tried.rows_place = absent; });
        moved("text in the context", [](at& tried) { tried.text_place = context_end - 1; });
        moved("text in the buffers", [](at& tried) { tried.text_place = buffers_end - 1; });
        moved("text in the rows", [](at& tried) { tried.text_place = rows_end - 1; });
        moved("no text", [](at& tried) { tried.text_place = absent; });
        moved("no context", [](at& tried) { tried.context_place = absent; });
        moved("no buffers", [](at& tried) { tried.buffers_place = absent; });
        constexpr std::array<std::string_view, 3> names{"counts", "outcome", "refusal"};
        for (std::size_t i = 0; i < names.size(); ++i)
            for (const auto place : {context_end - 8, buffers_end - 8, rows_end - 8, text_end - 8})
                moved(names.at(i), [&](at& tried) {
                    tried.records.at(i) = place;
                    tried.clears.at(i) = false;
                });

        test::product_document document;
        const auto world = document.publish(one_deck_world());
        const auto run = [&](const walk_call& tried, khaoz_status status) {
            CAPTURE(tried.name);
            CAPTURE(tried.records[0]);
            CAPTURE(tried.records[1]);
            CAPTURE(tried.records[2]);
            test::arena storage(at::bytes);
            storage.put(at::context, world.context);
            storage.put(at::buffers, khaoz_tiles_walk_buffers{place_in<khaoz_tiles_walk_row>(storage, tried.rows_place),
                                                              place_in<std::uint8_t>(storage, tried.text_place),
                                                              at::row_room, at::text_room});
            auto wanted = storage;
            for (std::size_t i = 0; i < tried.records.size(); ++i)
                if (tried.clears.at(i))
                    wanted.clear(tried.records.at(i), at::sizes.at(i));
            CHECK(tried.call(world.lease.token, storage) == status);
            if (status == KHAOZ_OK) {
                const auto read = read_walk(world.lease.token, world.context, home, {at::row_room, at::text_room});
                wanted.put(at::rows, read.rows.front());
                for (std::size_t i = 0; i < read.text.size(); ++i)
                    wanted.put(at::text + i, read.text.at(i));
                wanted.put(at::counts, read.counts);
            }
            CHECK((storage.bytes() == wanted.bytes()));
        };
        run({"apart"}, KHAOZ_OK);
        for (const auto& tried : refused)
            run(tried, KHAOZ_ERROR_INVALID_ARGUMENT);
    }
}
