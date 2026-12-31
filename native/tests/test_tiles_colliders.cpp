#include "khaoz/khaoz_tiles.h"
#include "tiles_product_fixture.hpp"
#include "tiles_trace_rows.hpp"
#include "tiles_walk_fixture.hpp"
#include "worlddata/tiles/byte_codec.hpp"
#include "worldstore_checks.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <optional>
#include <ostream>
#include <span>
#include <string>
#include <utility>
#include <vector>

#include <doctest/doctest.h>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;
namespace test = khaoz::test;
using test::walk::deck;
using test::walk::level;
using test::walk::walkable;

region_object placed(std::int64_t id, const char* key, tile_coord tile) {
    auto object = test::stored_object(std::string(key), tile);
    object.id = id;
    return object;
}

catalog_archetype solid(const char* key, std::optional<float> height) {
    auto entry = walkable(std::string(key), {1, 1}, std::nullopt);
    entry.collision = collision_kind::solid;
    entry.collision_height = height;
    return entry;
}

test::product_input collider_world(region_coord region = {0, 0}, std::optional<float> low_height = 1.0F) {
    constexpr std::size_t side = region_edge;
    const auto tile = [&](std::int32_t at) {
        return tile_coord{region.rx * region_edge + at, region.rz * region_edge + at, 0};
    };
    auto body = level(region, 100,
                      {placed(1, "wall", tile(4)), placed(2, "low", tile(8)), placed(2, "high", tile(8)),
                       placed(3, "deck", tile(12)), placed(4, "dropped", tile(16))});
    auto underlay = std::vector<std::uint16_t>(side * side, 1);
    auto settings = std::vector<std::uint8_t>(side * side, tile_setting::NoDraw);
    auto heights = std::vector<std::int16_t>(side * side, 100);
    underlay.at(2 * side + 2) = 0;
    settings.at(side - 1) = 0;
    heights.at(side - 1) = 200;
    heights.at(2 * side - 1) = 250;
    auto& plane = body.planes.front();
    plane.underlay.emplace(std::span(underlay));
    plane.settings.emplace(std::span(settings));
    plane.heights.emplace(std::span(heights));
    auto wall = solid("wall", 2.0F);
    wall.collision = collision_kind::wall;
    auto rejected_deck = deck(0.5F);
    rejected_deck.min_x = 1.0F;
    rejected_deck.max_x = 0.0F;
    auto dropped = solid("dropped", 1.0F);
    dropped.collision_boxes.emplace().push_back(catalog_box{});
    return test::catalog_world({std::move(body)},
                               {std::move(wall), solid("low", low_height), solid("high", 2.0F),
                                walkable(std::string("deck"), {1, 1}, test::walk::slots{deck(0.5F), rejected_deck}),
                                std::move(dropped)});
}

/// One wall and more empty decks than the count of the rows trusts.
test::product_input crowded_world(std::optional<float> wall_height) {
    std::vector<region_object> objects{placed(1, "wall", {3, 3, 0})};
    for (std::int64_t id = 2; id < 67; ++id)
        objects.push_back(placed(id, "decks", {5, 5, 0}));
    auto body = level({0, 0}, 100, std::move(objects));
    body.planes.front().underlay.emplace(std::size_t{region_edge} * region_edge, std::uint16_t{1});
    auto wall = solid("wall", wall_height);
    wall.collision = collision_kind::wall;
    auto empty = deck(1.0F);
    empty.min_x = 1.0F;
    empty.max_x = 0.0F;
    return test::catalog_world(
        {std::move(body)}, {std::move(wall), walkable(std::string("decks"), {1, 1}, test::walk::slots(65'536, empty))});
}

std::string hex(const std::uint8_t (&bytes)[32]) {
    digest256 digest{};
    std::ranges::transform(bytes, digest.begin(), [](std::uint8_t value) { return static_cast<std::byte>(value); });
    return digest_hex(digest);
}

} // namespace

TEST_SUITE("tiles_colliders") {
    TEST_CASE("static collider rows and their digest keep the managed answer") {
        test::product_document document;
        const auto held = document.publish(collider_world());
        std::array<khaoz_tiles_collider_row, 8> rows{};
        std::array<khaoz_tiles_vec3, 6> vertices{};
        std::array<std::int32_t, 6> indices{};
        const khaoz_tiles_collider_options options{0.25F, 3.0F, 0.25F};
        khaoz_tiles_collider_buffers buffers{};
        khaoz_tiles_collider_counts counts{};
        khaoz_tiles_product_outcome outcome{};
        khaoz_tiles_refusal refusal{};
        const auto read = [&] {
            return khaoz_tiles_read_colliders(held.lease.token, &held.context, &options, &buffers, &counts, &outcome,
                                              &refusal);
        };
        REQUIRE(read() == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        REQUIRE(counts.rows_required == rows.size());
        REQUIRE(counts.points_required == vertices.size());
        rows.front().kind = 255;
        vertices.front().x = -9.0F;
        indices.front() = -9;
        buffers = {rows.data(), vertices.data(), indices.data(), counts.rows_required - 1, counts.points_required};
        REQUIRE(read() == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        CHECK(counts.rows_written == 0);
        CHECK(counts.points_written == 0);
        CHECK(rows.front().kind == 255);
        CHECK(vertices.front().x == -9.0F);
        CHECK(indices.front() == -9);
        buffers.row_capacity = counts.rows_required;
        --buffers.point_capacity;
        REQUIRE(read() == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        CHECK(rows.front().kind == 255);
        CHECK(vertices.front().x == -9.0F);
        CHECK(indices.front() == -9);
        buffers.point_capacity = counts.points_required;
        REQUIRE(read() == KHAOZ_OK);
        REQUIRE(counts.rows_written == rows.size() - 2);
        REQUIRE(counts.points_written == vertices.size());
        const std::array<std::uint8_t, 6> kinds{KHAOZ_TILES_COLLIDER_GROUND,  KHAOZ_TILES_COLLIDER_WALL,
                                                KHAOZ_TILES_COLLIDER_BLOCKED, KHAOZ_TILES_COLLIDER_OBJECT,
                                                KHAOZ_TILES_COLLIDER_OBJECT,  KHAOZ_TILES_COLLIDER_WALK_SURFACE};
        CHECK(
            std::ranges::equal(std::span(rows).first(counts.rows_written), kinds, {}, &khaoz_tiles_collider_row::kind));
        CHECK((indices == std::array<std::int32_t, 6>{0, 2, 1, 3, 5, 4}));
        CHECK(vertices[1].x == 64.0F);
        CHECK(vertices[1].y == 2.0F);
        CHECK(rows[0].maximum.y == std::nextafter(2.5F, std::numeric_limits<float>::infinity()));
        CHECK(rows[1].position.x == 4.0F);
        CHECK(rows[1].position.z == -4.5F);
        CHECK(rows[2].tile.x == 2);
        CHECK(rows[2].tile.z == 2);
        CHECK(rows[3].half_extents.y == 0.5F);
        CHECK(rows[4].half_extents.y == 1.0F);
        CHECK(rows[5].half_extents.y == 0.125F);
        CHECK(hex(counts.hash) == "03b063e3b7ca1213a72395ad17479b0c45489cba10293f8a423fdfb35796a546");
    }

    TEST_CASE("ground and collider exports keep the translated negative region answer") {
        test::product_document document;
        const auto held = document.publish(collider_world({-1, -1}));
        khaoz_tiles_ground_snapshot_buffers buffers{};
        khaoz_tiles_ground_snapshot_counts counts{};
        khaoz_tiles_product_outcome outcome{};
        khaoz_tiles_refusal refusal{};
        const auto read = [&](std::uint8_t content_id = 1) {
            return khaoz_tiles_read_ground_snapshot(held.lease.token, &held.context, content_id, &buffers, &counts,
                                                    &outcome, &refusal);
        };
        REQUIRE(read() == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        REQUIRE(counts.cells_required == 1);
        REQUIRE(counts.triangles_required == 2);
        khaoz_tiles_ground_snapshot_cell cell{99, 0, 0, 0};
        std::array<khaoz_tiles_ground_snapshot_triangle, 2> triangles{};
        triangles.front().first.x = 99.0F;
        buffers = {&cell, triangles.data(), 1, counts.triangles_required - 1};
        REQUIRE(read() == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        CHECK(counts.cells_written == 0);
        CHECK(counts.triangles_written == 0);
        CHECK(cell.x == 99);
        CHECK(triangles.front().first.x == 99.0F);
        buffers.triangle_capacity = counts.triangles_required;
        --buffers.cell_capacity;
        REQUIRE(read() == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        CHECK((counts.cells_written == 0 && counts.triangles_written == 0));
        CHECK(cell.x == 99);
        CHECK(triangles.front().first.x == 99.0F);
        buffers.cell_capacity = counts.cells_required;
        REQUIRE(read() == KHAOZ_OK);
        CHECK(counts.cells_written == 1);
        CHECK(counts.triangles_written == 2);
        CHECK((cell.x == -1 && cell.z == -64 && cell.first == 0 && cell.count == 2));
        const float infinity = std::numeric_limits<float>::infinity();
        CHECK(counts.minimum_y == std::nextafter(0.0F, -infinity));
        CHECK(counts.maximum_y == std::nextafter(2.5F, infinity));
        CHECK(triangles[0].first.y == 2.0F);
        CHECK(triangles[0].third.y == 2.5F);
        CHECK(hex(counts.fingerprint) == "dfda46a8dc19523fb1f595eeaca9a2c443ea32516699ff35dab4203140f7840f");

        REQUIRE(read(2) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK((test::all_zero(counts) && test::all_zero(outcome) && test::all_zero(refusal)));
        CHECK(cell.x == -1);

        std::array<khaoz_tiles_collider_row, 8> rows{};
        std::array<khaoz_tiles_vec3, 6> vertices{};
        std::array<std::int32_t, 6> indices{};
        const khaoz_tiles_collider_options options{0.25F, 3.0F, 0.25F};
        const khaoz_tiles_collider_buffers collider_buffers{rows.data(), vertices.data(), indices.data(), 8, 6};
        khaoz_tiles_collider_counts collider_counts{};
        REQUIRE(khaoz_tiles_read_colliders(held.lease.token, &held.context, &options, &collider_buffers,
                                           &collider_counts, &outcome, &refusal) == KHAOZ_OK);
        REQUIRE((collider_counts.rows_written == 6 && collider_counts.points_written == 6));
        CHECK((test::all_zero(outcome) && test::all_zero(refusal)));
        CHECK((rows[0].region.rx == -1 && rows[0].region.rz == -1));
        CHECK((rows[0].position.x == -64.0F && rows[0].position.z == 64.0F));
        CHECK((vertices[1].x == 64.0F && vertices[1].y == 2.0F));
        CHECK((rows[1].position.x == -60.0F && rows[1].position.z == 59.5F));
        CHECK((rows[2].tile.x == -62 && rows[2].tile.z == -62));
    }

    TEST_CASE("dropped rows neither ask for room nor hide a refusal") {
        test::product_document document;
        const khaoz_tiles_collider_options options{0.25F, 3.0F, 0.25F};
        khaoz_tiles_collider_buffers buffers{};
        khaoz_tiles_collider_counts counts{};
        khaoz_tiles_product_outcome outcome{};
        khaoz_tiles_refusal refusal{};
        const auto read = [&](const auto& held) {
            return khaoz_tiles_read_colliders(held.lease.token, &held.context, &options, &buffers, &counts, &outcome,
                                              &refusal);
        };
        {
            const auto held = document.publish(crowded_world(2.0F));
            REQUIRE(read(held) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
            REQUIRE((counts.rows_required == 2 && counts.points_required == 24'576));
            std::array<khaoz_tiles_collider_row, 2> rows{};
            std::vector<khaoz_tiles_vec3> vertices(counts.points_required);
            std::vector<std::int32_t> indices(counts.points_required);
            buffers = {rows.data(), vertices.data(), indices.data(), counts.rows_required, counts.points_required};
            REQUIRE(read(held) == KHAOZ_OK);
            CHECK((counts.rows_written == 2 && counts.points_written == 24'576));
            CHECK((rows[0].kind == KHAOZ_TILES_COLLIDER_GROUND && rows[1].kind == KHAOZ_TILES_COLLIDER_WALL));
        }
        buffers = {};
        const auto held = document.publish(crowded_world(std::nullopt));
        REQUIRE(read(held) == KHAOZ_OK);
        CHECK(refusal.reason == KHAOZ_TILES_REASON_COLLIDER_COLLISION_HEIGHT_MISSING);
        CHECK(refusal.object_id == 1);
        REQUIRE(khaoz_tiles_release_refusal(refusal.detail) == KHAOZ_OK);
    }

    TEST_CASE("collider export reports missing height identifiers and rejects invalid options") {
        test::product_document document;
        const auto held = document.publish(collider_world({-1, -1}, std::nullopt));
        std::array<khaoz_tiles_collider_row, 8> rows{};
        std::array<khaoz_tiles_vec3, 6> positions{};
        std::array<std::int32_t, 6> indices{};
        const khaoz_tiles_collider_buffers buffers{rows.data(), positions.data(), indices.data(), 8, 6};
        khaoz_tiles_collider_counts counts{};
        khaoz_tiles_product_outcome outcome{};
        khaoz_tiles_refusal refusal{};
        const auto read = [&](const khaoz_tiles_collider_options& options) {
            return khaoz_tiles_read_colliders(held.lease.token, &held.context, &options, &buffers, &counts, &outcome,
                                              &refusal);
        };
        rows.front().kind = 255;
        REQUIRE(read({0.25F, 3.0F, 0.25F}) == KHAOZ_OK);
        CHECK((counts.rows_written == 0 && counts.points_written == 0 && rows.front().kind == 255));
        CHECK(test::all_zero(outcome));
        CHECK((refusal.present == 1 && refusal.has_reason == 1 && refusal.family == KHAOZ_TILES_FAMILY_WORLD));
        CHECK(refusal.reason == KHAOZ_TILES_REASON_COLLIDER_COLLISION_HEIGHT_MISSING);
        CHECK((refusal.scalar_presence & KHAOZ_TILES_HAS_OBJECT_ID) != 0);
        CHECK(refusal.object_id == 2);

        std::uint32_t size{};
        REQUIRE(khaoz_tiles_read_refusal(refusal.detail, nullptr, 0, &size) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        std::vector<std::uint8_t> bytes(size);
        REQUIRE(khaoz_tiles_read_refusal(refusal.detail, bytes.data(), size, &size) == KHAOZ_OK);
        REQUIRE(khaoz_tiles_release_refusal(refusal.detail) == KHAOZ_OK);
        trace::row_reader fields(std::as_bytes(std::span(bytes)));
        const auto count = fields.word();
        REQUIRE(count == 3);
        for (std::uint32_t i = 0; i < count; ++i) {
            const auto header = fields.word();
            const auto value = fields.block();
            trace::row_reader field(value);
            switch (header & 0xffffU) {
            case KHAOZ_TILES_FIELD_ARCHETYPE_ID:
                CHECK((header >> 16U) == (0x100U | KHAOZ_TILES_WIRE_UTF8));
                CHECK(std::ranges::equal(value, std::as_bytes(std::span("low", std::size_t{3}))));
                break;
            case KHAOZ_TILES_FIELD_COLLISION_KIND:
                CHECK((header >> 16U) == (0x100U | KHAOZ_TILES_WIRE_I32));
                CHECK(trace::integer(field) == static_cast<std::int32_t>(collision_kind::solid));
                break;
            case KHAOZ_TILES_FIELD_TILE:
                CHECK((header >> 16U) == (0x100U | KHAOZ_TILES_WIRE_TILE_COORD));
                CHECK(trace::integer(field) == -56);
                CHECK(trace::integer(field) == -56);
                CHECK(trace::integer(field) == 0);
                break;
            default:
                FAIL_CHECK("Unexpected missing height identifier " << (header & 0xffffU));
                break;
            }
        }
        fields.end();

        REQUIRE(read({0.25F, 3.0F, 0.0F}) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK((test::all_zero(counts) && test::all_zero(outcome) && test::all_zero(refusal)));
        CHECK(rows.front().kind == 255);
    }
}
