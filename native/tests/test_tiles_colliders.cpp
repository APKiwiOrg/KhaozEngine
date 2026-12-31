#include "khaoz/khaoz_tiles.h"
#include "tiles_product_fixture.hpp"
#include "tiles_walk_fixture.hpp"
#include "worlddata/tiles/byte_codec.hpp"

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

catalog_archetype solid(const char* key, float height) {
    auto entry = walkable(std::string(key), {1, 1}, std::nullopt);
    entry.collision = collision_kind::solid;
    entry.collision_height = height;
    return entry;
}

test::product_input collider_world() {
    constexpr std::size_t side = region_edge;
    auto body = level({0, 0}, 100,
                      {placed(1, "wall", {4, 4, 0}), placed(2, "low", {8, 8, 0}), placed(2, "high", {8, 8, 0}),
                       placed(3, "deck", {12, 12, 0})});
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
    return test::catalog_world({std::move(body)},
                               {std::move(wall), solid("low", 1.0F), solid("high", 2.0F),
                                walkable(std::string("deck"), {1, 1}, test::walk::slots{deck(0.5F), rejected_deck})});
}

} // namespace

TEST_SUITE("tiles_colliders") {
    TEST_CASE("static collider rows and their digest keep the managed answer") {
        test::product_document document;
        const auto held = document.publish(collider_world());
        std::array<khaoz_tiles_collider_row, 7> rows{};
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
        REQUIRE(counts.rows_written == rows.size() - 1);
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
        digest256 hash{};
        std::ranges::transform(counts.hash, hash.begin(),
                               [](std::uint8_t value) { return static_cast<std::byte>(value); });
        CHECK(digest_hex(hash) == "03b063e3b7ca1213a72395ad17479b0c45489cba10293f8a423fdfb35796a546");
    }

    TEST_CASE("ground sizing fits exactly and short buffers stay untouched") {
        test::product_document document;
        const auto held = document.publish(collider_world());
        khaoz_tiles_ground_snapshot_buffers buffers{};
        khaoz_tiles_ground_snapshot_counts counts{};
        khaoz_tiles_product_outcome outcome{};
        khaoz_tiles_refusal refusal{};
        const auto read = [&] {
            return khaoz_tiles_read_ground_snapshot(held.lease.token, &held.context, 1, &buffers, &counts, &outcome,
                                                    &refusal);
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
        REQUIRE(read() == KHAOZ_OK);
        CHECK(counts.cells_written == 1);
        CHECK(counts.triangles_written == 2);
        CHECK(cell.x == 63);
        CHECK(cell.z == 0);
    }
}
