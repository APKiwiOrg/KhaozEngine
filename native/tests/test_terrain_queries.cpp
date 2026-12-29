#include "common/fp_scope.hpp"
#include "fp_test_environment.hpp"
#include "khaoz/khaoz_terrain.h"
#include "worlddata/terrain/queries.hpp"
#include "worldstore_test_document.hpp"

#include <array>
#include <bit>
#include <limits>

namespace {

struct flat_terrain : khaoz::test::OwnedWorldDocument {
    flat_terrain() {
        constexpr float infinity = std::numeric_limits<float>::infinity();
        const khaoz_terrain_biome_band band{-infinity, infinity, 3, 0, 0, {}};
        khaoz_terrain_config_desc config{};
        config.byte_size = sizeof(config);
        config.abi_version = khaoz_native_abi_version();
        config.bands = &band;
        config.band_count = 1;
        REQUIRE(khaoz_terrain_set_config(token, &config) == KHAOZ_OK);
    }
};

void check_position(const khaoz_terrain_vec3& actual, const khaoz_terrain_vec3& expected) {
    CHECK(std::bit_cast<uint32_t>(actual.x) == std::bit_cast<uint32_t>(expected.x));
    CHECK(std::bit_cast<uint32_t>(actual.y) == std::bit_cast<uint32_t>(expected.y));
    CHECK(std::bit_cast<uint32_t>(actual.z) == std::bit_cast<uint32_t>(expected.z));
}

} // namespace

TEST_SUITE("terrain_queries") {
    TEST_CASE("WalkabilityUsesInclusiveCorrectlyRoundedSlope") {
        const flat_terrain doc;
        khaoz_terrain_sculpt_tile tile{};
        tile.deltas[3 * 32 + 2] = 8;
        tile.deltas[3 * 32 + 1] = 7;
        tile.deltas[3 * 32 + 3] = 9;
        tile.deltas[2 * 32 + 2] = 6;
        tile.deltas[4 * 32 + 2] = 10;
        khaoz_terrain_sculpt_patch_desc patch{};
        patch.byte_size = sizeof(patch);
        patch.abi_version = khaoz_native_abi_version();
        patch.cell_size = 1;
        patch.upserts = &tile;
        patch.upsert_count = 1;
        REQUIRE(khaoz_terrain_patch_sculpt(doc.token, &patch) == KHAOZ_OK);

        constexpr uint32_t height_channel = KHAOZ_TERRAIN_GROUND_HEIGHT;
        constexpr uint32_t normal_channel = KHAOZ_TERRAIN_GROUND_NORMAL;
        constexpr uint32_t walkable_channel = KHAOZ_TERRAIN_GROUND_WALKABLE;
        constexpr uint32_t all_ground_channels = height_channel | normal_channel | walkable_channel;
        constexpr khaoz_terrain_vec3 normal{std::bit_cast<float>(0xbed105ebu), std::bit_cast<float>(0x3ed105ebu),
                                            std::bit_cast<float>(0xbf5105ebu)};
        constexpr auto slope = std::bit_cast<float>(0x3f933bc9u);
        struct cutoff_case {
            uint32_t cutoff_bits;
            uint8_t walkable;
        };
        constexpr std::array cutoffs{cutoff_case{0x3f933bc8u, 0}, cutoff_case{0x3f933bc9u, 1},
                                     cutoff_case{0x3f933bcau, 1}, cutoff_case{0x7fc00000u, 0}};

        const khaoz::test::RestoreFpEnvironment restore;
        khaoz::test::set_upward_with_flush();
        const int caller_exceptions = khaoz::test::seed_fp_exceptions();
        khaoz_terrain_ground_sample ground{};
        for (const auto& row : cutoffs) {
            CAPTURE(row.cutoff_bits);
            REQUIRE(khaoz_terrain_ground(doc.token, 2, 3, std::bit_cast<float>(row.cutoff_bits), all_ground_channels,
                                         &ground) == KHAOZ_OK);
            CHECK(ground.height == 11);
            check_position(ground.normal, normal);
            CHECK(ground.walkable == row.walkable);
        }
        CHECK(std::fetestexcept(FE_ALL_EXCEPT) == caller_exceptions);
        CHECK(std::fegetround() == FE_UPWARD);

        REQUIRE(khaoz_terrain_ground(doc.token, 2, 3, slope, walkable_channel, &ground) == KHAOZ_OK);
        CHECK(ground.height == 0);
        check_position(ground.normal, {});
        CHECK(ground.walkable == 1);

        REQUIRE(khaoz_terrain_ground(doc.token, 2, 3, slope, normal_channel, &ground) == KHAOZ_OK);
        CHECK(ground.height == 0);
        check_position(ground.normal, normal);
        CHECK(ground.walkable == 0);

        REQUIRE(khaoz_terrain_ground(doc.token, 2, 3, slope, height_channel, &ground) == KHAOZ_OK);
        CHECK(ground.height == 11);
        check_position(ground.normal, {});
        CHECK(ground.walkable == 0);

        CHECK(khaoz_terrain_ground(doc.token, 2, 3, slope, 8u, &ground) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(khaoz_terrain_ground(doc.token, 2, 3, slope, all_ground_channels, nullptr) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
    }

    TEST_CASE("LeasedQueriesRetainTheVersionAfterEditAndDocumentDestruction") {
        khaoz_worldstore_lease_info original{};
        khaoz::test::RetainedLease retained;
        {
            const flat_terrain doc;
            REQUIRE(khaoz_worldstore_lease_current(doc.token, &original) == KHAOZ_OK);
            retained.token = original.lease;
            khaoz_terrain_sculpt_tile tile{};
            tile.deltas[0] = 2;
            khaoz_terrain_sculpt_patch_desc patch{};
            patch.byte_size = sizeof(patch);
            patch.abi_version = khaoz_native_abi_version();
            patch.cell_size = 1;
            patch.upserts = &tile;
            patch.upsert_count = 1;
            REQUIRE(khaoz_terrain_patch_sculpt(doc.token, &patch) == KHAOZ_OK);

            khaoz_terrain_field_sample current{};
            REQUIRE(khaoz_terrain_sample_field(doc.token, 0, 0, KHAOZ_TERRAIN_HEIGHT, &current) == KHAOZ_OK);
            CHECK(current.height == 5);
            CHECK(khaoz_terrain_sample_field_lease(doc.token, 0, 0, KHAOZ_TERRAIN_HEIGHT, &current) ==
                  KHAOZ_ERROR_WRONG_KIND);
        }

        khaoz_terrain_field_sample field{};
        khaoz_terrain_ground_sample ground{};
        const khaoz_terrain_ray_desc ray{sizeof(ray), khaoz_native_abi_version(), {0, 8, 0}, {0, -1, 0}, 8, 1, 0};
        khaoz_terrain_ray_hit hit{};
        REQUIRE(khaoz_terrain_sample_field_lease(original.lease, 0, 0, KHAOZ_TERRAIN_HEIGHT, &field) == KHAOZ_OK);
        REQUIRE(khaoz_terrain_ground_lease(original.lease, 0, 0, 0, KHAOZ_TERRAIN_GROUND_HEIGHT, &ground) == KHAOZ_OK);
        REQUIRE(khaoz_terrain_raycast_lease(original.lease, &ray, &hit) == KHAOZ_OK);
        REQUIRE(retained.release() == KHAOZ_OK);

        CHECK(field.height == 3);
        CHECK(ground.height == 3);
        CHECK(hit.hit == 1);
        check_position(hit.position, {0, 3, 0});
        CHECK(khaoz_terrain_sample_field_lease(original.lease, 0, 0, KHAOZ_TERRAIN_HEIGHT, &field) ==
              KHAOZ_ERROR_STALE_HANDLE);
        CHECK(khaoz_terrain_ground_lease(original.lease, 0, 0, 0, KHAOZ_TERRAIN_GROUND_HEIGHT, &ground) ==
              KHAOZ_ERROR_STALE_HANDLE);
        CHECK(khaoz_terrain_raycast_lease(original.lease, &ray, &hit) == KHAOZ_ERROR_STALE_HANDLE);
    }

    TEST_CASE("RayMarchPreservesEndpointAndMiss") {
        const flat_terrain doc;
        constexpr khaoz_terrain_ray_desc ray{
            sizeof(ray), khaoz_native_abi_version(), {1, 8, -2}, {2, -4, 1}, 1.375f, 1, 0};
        khaoz_terrain_ray_hit result{};
        REQUIRE(khaoz_terrain_raycast(doc.token, &ray, &result) == KHAOZ_OK);
        CHECK(result.hit == 1);
        check_position(result.position, {3.75f, 3, -0.625f});

        auto refined = ray;
        refined.bisect_iterations = 4;
        REQUIRE(khaoz_terrain_raycast(doc.token, &refined, &result) == KHAOZ_OK);
        CHECK(result.hit == 1);
        check_position(result.position, {3.515625f, 3, -0.7421875f});

        for (const float limit : {1.125f, 0.0f, -1.0f}) {
            CAPTURE(limit);
            auto miss = ray;
            miss.max_distance = limit;
            result = {{7, 8, 9}, 1, {1, 2, 3}};
            REQUIRE(khaoz_terrain_raycast(doc.token, &miss, &result) == KHAOZ_OK);
            CHECK(result.hit == 0);
            check_position(result.position, {});
            CHECK(result.reserved[0] == 0);
            CHECK(result.reserved[1] == 0);
            CHECK(result.reserved[2] == 0);
        }

        auto origin_below = ray;
        origin_below.origin = {2, 2, -3};
        origin_below.max_distance = -1;
        REQUIRE(khaoz_terrain_raycast(doc.token, &origin_below, &result) == KHAOZ_OK);
        CHECK(result.hit == 1);
        check_position(result.position, origin_below.origin);

        auto cancellation = ray;
        cancellation.origin = {-1, 4, 0};
        cancellation.direction = {0x1.000002p0f, -2, 0};
        cancellation.max_distance = 0x1.fffffep-1f;
        {
            const khaoz::test::RestoreFpEnvironment restore;
            khaoz::test::set_upward_with_flush();
            const int caller_exceptions = khaoz::test::seed_fp_exceptions();
            REQUIRE(khaoz_terrain_raycast(doc.token, &cancellation, &result) == KHAOZ_OK);
            CHECK(result.hit == 1);
            check_position(result.position, {0, 3, 0});
            CHECK(std::fetestexcept(FE_ALL_EXCEPT) == caller_exceptions);
            CHECK(std::fegetround() == FE_UPWARD);
        }

        auto stalled = ray;
        stalled.max_distance = 33554432.0f;
        {
            const khaoz::fp::FpScope scope;
            CHECK(khaoz::worlddata::terrain::advance_ray_distance(16777216.0f, stalled) == 33554432.0f);
        }

        constexpr float nan = std::numeric_limits<float>::quiet_NaN();
        for (const float invalid_step : {nan, 0.0f, -1.0f}) {
            CAPTURE(invalid_step);
            auto invalid = ray;
            invalid.step = invalid_step;
            CHECK(khaoz_terrain_raycast(doc.token, &invalid, &result) == KHAOZ_ERROR_INVALID_ARGUMENT);
        }
        auto invalid = ray;
        invalid.max_distance = nan;
        CHECK(khaoz_terrain_raycast(doc.token, &invalid, &result) == KHAOZ_ERROR_INVALID_ARGUMENT);
        invalid = ray;
        invalid.bisect_iterations = -1;
        CHECK(khaoz_terrain_raycast(doc.token, &invalid, &result) == KHAOZ_ERROR_INVALID_ARGUMENT);
        invalid = ray;
        --invalid.byte_size;
        CHECK(khaoz_terrain_raycast(doc.token, &invalid, &result) == KHAOZ_ERROR_INVALID_ARGUMENT);
        invalid = ray;
        ++invalid.abi_version;
        CHECK(khaoz_terrain_raycast(doc.token, &invalid, &result) == KHAOZ_ERROR_UNSUPPORTED);
        CHECK(khaoz_terrain_raycast(doc.token, nullptr, &result) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(khaoz_terrain_raycast(doc.token, &ray, nullptr) == KHAOZ_ERROR_INVALID_ARGUMENT);
    }
}
