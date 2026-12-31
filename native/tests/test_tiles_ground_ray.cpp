#include "worlddata/tiles/ground_ray.hpp"

#include "common/fp_scope.hpp"
#include "fp_test_environment.hpp"
#include "tiles_format_replay.hpp"
#include "tiles_inventory.hpp"
#include "tiles_manifest_frame.hpp"
#include "tiles_outcome_rows.hpp"
#include "tiles_product_fixture.hpp"
#include "tiles_query_rows.hpp"
#include "tiles_query_storage.hpp"
#include "tiles_world_replay.hpp"
#include "worlddata/tiles/vector_math.hpp"
#include "worldstore_checks.hpp"

#include <array>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <ostream>
#include <vector>

#include <doctest/doctest.h>

namespace khaoz::worlddata::tiles::trace {
namespace {

void ray_rows(const fp::FpScope& scope, const version& world, row_reader& input, manifest_frame& rows) {
    product_outcome outcome;
    const auto hit = raycast_ground(scope, world, read_ray_request(input), outcome);
    if (!add_failure(rows, outcome))
        add_hit(rows, hit);
}

} // namespace

void replay_ground_ray(const tile_command& step, row_sink& sink) {
    row_reader input(step.input.payload);
    REQUIRE(input.word() == 7);
    REQUIRE(inventory_member(step.entry, "operation").string() == "raycast-ground");
    replay_worlds(step, input, {ground_world_bytes, read_ground_world, ray_rows}, sink);
}

} // namespace khaoz::worlddata::tiles::trace

namespace {
using namespace khaoz::worlddata::tiles;
namespace test = khaoz::test;
using test::all_zero;

constexpr std::size_t tiles_per_region = 4096;
constexpr vec3 down{0.0F, -1.0F, 0.0F}, up{0.0F, 1.0F, 0.0F};

struct soil_tile {
    std::size_t x, z;
};

/// Level ground at zero on the listed tiles and void elsewhere.
test::region_draft soil_on(const std::vector<soil_tile>& soil, region_coord region = {0, 0}) {
    auto body = test::empty_region(region);
    body.planes.front().underlay.emplace(tiles_per_region);
    for (const auto& [x, z] : soil)
        test::set_tile(body.planes.front().underlay, z * 64 + x, 9);
    return body;
}

khaoz_tiles_ray_request request_at(const vec3& origin, const vec3& direction, std::int32_t plane = 0) {
    return {static_cast<std::uint32_t>(sizeof(khaoz_tiles_ray_request)),
            khaoz_native_abi_version(),
            plane,
            {origin.x, origin.y, origin.z},
            {direction.x, direction.y, direction.z},
            10.0F};
}

bool is_at(const vec3& point, const vec3& wanted) {
    return point.x == wanted.x && point.y == wanted.y && point.z == wanted.z;
}

} // namespace

TEST_SUITE("tiles_ground_ray") {
    TEST_CASE("EqualCrossingVisitsZFirst") {
        auto input = test::empty_world();
        input.residents = {soil_on({{10, 11}, {20, 11}, {30, 9}, {40, 9}, {11, 20}, {50, 50}})};
        test::product_document document;
        const auto world = document.publish(input);
        const khaoz::fp::FpScope scope;
        product_outcome outcome;
        const auto cast = [&](const vec3& origin, const vec3& direction) {
            return raycast_ground(scope, *world.snapshot, {0, origin, direction, 10.0F}, outcome);
        };
        // Each ray leaves the middle of a void tile through the corner that it shares with the soil tile.
        struct crossing {
            float x;
            vec3 direction;
            tile_coord tile;
        };
        constexpr std::array crossings{
            crossing{10.5F, {1.0F, -1.0F, -1.0F}, {10, 11, 0}}, crossing{20.5F, {-1.0F, -1.0F, -1.0F}, {20, 11, 0}},
            crossing{30.5F, {1.0F, -1.0F, 1.0F}, {30, 9, 0}}, crossing{40.5F, {-1.0F, -1.0F, 1.0F}, {40, 9, 0}}};
        for (const auto& [x, direction, tile] : crossings) {
            CAPTURE(x);
            const auto hit = cast({x, 0.5F, -10.5F}, direction);
            CHECK(hit.found);
            CHECK((hit.tile.x == tile.x && hit.tile.z == tile.z && hit.tile.plane == tile.plane));
            CHECK(is_at(hit.point, {x + 0.5F * direction.x, 0.0F, -10.5F + 0.5F * direction.z}));
        }
        // Soil on the tile that an X step would enter first is never reached.
        CHECK_FALSE(cast({10.5F, 0.5F, -20.5F}, {1.0F, -1.0F, -1.0F}).found);
        for (const float side : {2.0F, -2.0F}) {
            CAPTURE(side);
            const auto hit = cast({50.5F, side, -50.5F}, side > 0.0F ? down : up);
            CHECK((hit.found && hit.tile.x == 50 && hit.tile.z == 50));
            CHECK((is_at(hit.point, {50.5F, 0.0F, -50.5F}) && hit.distance_metres == 2.0F));
        }
        CHECK_FALSE(outcome.failed());
    }

    TEST_CASE("GroundRayCrossesBetweenNegativeTiles") {
        auto input = test::empty_world();
        input.residents = {soil_on({{10, 11}}, {-1, -1})};
        test::product_document document;
        const auto world = document.publish(input);
        const khaoz::fp::FpScope scope;
        product_outcome outcome;
        const auto hit =
            raycast_ground(scope, *world.snapshot, {0, {-54.5F, 1.0F, 52.5F}, {1.0F, -1.0F, 0.0F}, 10.0F}, outcome);
        REQUIRE(hit.found);
        CHECK((hit.tile == tile_coord{-54, -53, 0}));
        CHECK(hit.point.x == doctest::Approx(-53.5F));
        CHECK(hit.point.y == doctest::Approx(0.0F));
        CHECK(hit.point.z == 52.5F);
        CHECK_FALSE(outcome.failed());
    }

    TEST_CASE("VectorOperationsRoundEveryProductAndSum") {
        const khaoz::fp::FpScope scope;
        // The square of `a` rounds to `s` and is 2^-24 more, so an unrounded product leaves that term behind.
        constexpr float a = 0x1.001p0F, s = 0x1.002p0F, tiny = 0x1p-30F;
        CHECK(is_at(cross(scope, {a, s, a}, {1.0F, a, 1.0F}), {0.0F, 0.0F, 0.0F}));
        CHECK(is_at(cross(scope, {1.0F, 0.0F, 0.0F}, {0.0F, 1.0F, 0.0F}), {0.0F, 0.0F, 1.0F}));
        CHECK(dot(scope, {a, -s, 0.0F}, {a, 1.0F, 0.0F}) == 0.0F);
        CHECK(dot(scope, {-s, a, 0.0F}, {1.0F, a, 0.0F}) == 0.0F);
        CHECK(dot(scope, {-s, 0.0F, a}, {1.0F, 0.0F, a}) == 0.0F);
        CHECK(dot(scope, {1.0F, -1.0F, tiny}, {1.0F, 1.0F, 1.0F}) == tiny);
        CHECK_FALSE(std::signbit(dot(scope, {1.0F, 1.0F, 1.0F}, {-0.0F, -0.0F, -0.0F})));

        constexpr vec3 uneven{9.52F, 7.14F, 9.67F};
        CHECK(dot(scope, uneven, uneven) == 235.118927F);
        CHECK(length(scope, uneven) == 15.3335886F);
        CHECK(is_at(normalize(scope, uneven), {0.620859265F, 0.465644419F, 0.630641699F}));
        CHECK(is_at(normalize(scope, {0.0F, -2e19F, 0.0F}), {0.0F, 0.0F, 0.0F}));
        CHECK(std::isnan(normalize(scope, {0.0F, 0.0F, 0.0F}).x));
    }

    TEST_CASE("RayExportKeepsMissFailureRefusalAndTransportApart") {
        auto input = test::empty_world();
        // Tile (0, 0) has its four corners. Tile (1, 0) misses its northeast one.
        input.residents = {soil_on({{0, 0}, {1, 0}})};
        input.residents.front().planes.front().heights.emplace(66, std::int16_t{0});
        test::product_document document;
        auto world = document.publish_drafted(input);
        auto context = world.context;
        const auto lease = world.lease.token;
        khaoz_tiles_ray_hit hit{};
        khaoz_tiles_product_outcome outcome{};
        khaoz_tiles_refusal refusal{};
        const auto cast = [&](const khaoz_tiles_ray_request& request) {
            test::dirty(hit, outcome, refusal);
            return test::with_hostile_fp(
                [&] { return khaoz_tiles_raycast_ground(lease, &context, &request, &hit, &outcome, &refusal); });
        };
        constexpr vec3 above{0.5F, 2.0F, -0.5F}, still{0.0F, 0.0F, 0.0F};

        CHECK(cast(request_at(above, down)) == KHAOZ_OK);
        CHECK((hit.found == 1 && hit.tile.x == 0 && hit.tile.z == 0 && hit.tile.plane == 0));
        CHECK((is_at({hit.point.x, hit.point.y, hit.point.z}, {0.5F, 0.0F, -0.5F}) && hit.distance_metres == 2.0F));
        CHECK((all_zero(hit.reserved) && all_zero(outcome) && all_zero(refusal)));

        auto unlimited = request_at(above, down, 1);
        unlimited.max_metres = std::numeric_limits<float>::quiet_NaN();
        for (const auto& missed : {request_at(above, up), request_at(above, still), request_at(above, still, 1),
                                   request_at({5.5F, 2.0F, -0.5F}, down), unlimited}) {
            CAPTURE(missed.plane);
            CAPTURE(missed.origin.x);
            CAPTURE(missed.direction.y);
            CHECK(cast(missed) == KHAOZ_OK);
            CHECK((all_zero(hit) && all_zero(outcome) && all_zero(refusal)));
        }
        CHECK(cast(request_at(above, down, 1)) == KHAOZ_OK);
        CHECK((outcome.kind == KHAOZ_TILES_OUTCOME_ARGUMENT_OUT_OF_RANGE &&
               outcome.parameter == KHAOZ_TILES_PARAMETER_PLANE && outcome.plane == 1));
        CHECK((all_zero(hit) && all_zero(refusal)));
        CHECK(cast(request_at(above, {1.0F, -1.0F, 0.0F})) == KHAOZ_OK);
        CHECK((outcome.kind == KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE &&
               outcome.field == KHAOZ_TILES_OUTCOME_FIELD_HEIGHTS && outcome.index == 66));
        CHECK((all_zero(hit) && all_zero(refusal)));

        ++context.expected_lineage;
        CHECK(cast(request_at(above, down)) == KHAOZ_OK);
        CHECK(refusal.reason == KHAOZ_TILES_WRONG_LINEAGE);
        CHECK((all_zero(hit) && all_zero(outcome)));
        --context.expected_lineage;
        REQUIRE(world.lease.release() == KHAOZ_OK);
        CHECK(cast(request_at(above, down)) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK((all_zero(hit) && all_zero(outcome) && all_zero(refusal)));
    }

    TEST_CASE("RayExportLeavesSharedStorageAloneAndClearsTheRest") {
        auto input = test::empty_world();
        input.residents = {soil_on({{0, 0}})};
        test::product_document document;
        const auto world = document.publish(input);
        test::query::check_storage(khaoz_tiles_raycast_ground, world, request_at({0.5F, 2.0F, -0.5F}, down),
                                   khaoz_tiles_ray_hit{{0, 0, 0}, {0.5F, 0.0F, -0.5F}, 2.0F, 1, {}});
    }
}
