#include "worlddata/tiles/ground_height.hpp"

#include "common/fp_scope.hpp"
#include "fp_test_environment.hpp"
#include "tiles_format_replay.hpp"
#include "tiles_ground_checks.hpp"
#include "tiles_inventory.hpp"
#include "tiles_manifest_frame.hpp"
#include "tiles_outcome_rows.hpp"
#include "tiles_product_fixture.hpp"
#include "tiles_query_rows.hpp"
#include "tiles_query_storage.hpp"
#include "tiles_world_replay.hpp"
#include "worldstore_checks.hpp"

#include <array>
#include <bit>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <ostream>

#include <doctest/doctest.h>

namespace khaoz::worlddata::tiles::trace {
namespace {

void add_drawn(const fp::FpScope& scope, const version& world, height_request query, manifest_frame& rows) {
    product_outcome outcome;
    const auto drawn = sample_ground(scope, world, query, outcome);
    if (!add_failure(rows, outcome))
        add_height(rows, drawn);
}

void ground_rows(const fp::FpScope& scope, const version& world, row_reader& input, manifest_frame& rows) {
    add_drawn(scope, world, read_height_request(input), rows);
}

void both_rows(const fp::FpScope& scope, const version& world, row_reader& input, manifest_frame& rows) {
    const auto query = read_height_request(input);
    add_drawn(scope, world, query, rows);
    product_outcome outcome;
    const auto bilinear = sample_bilinear(scope, world, query, outcome);
    if (!add_failure(rows, outcome))
        rows.number(3, field_type::f32, portable(bilinear.metres));
}

} // namespace

void replay_drawn(const tile_command& step, row_sink& sink) {
    row_reader input(step.input.payload);
    const auto operation = input.word();
    const bool both = operation == 6;
    REQUIRE((both || operation == 5));
    REQUIRE(inventory_member(step.entry, "operation").string() == (both ? "sample-both" : "sample-ground"));
    replay_worlds(step, input, {ground_world_bytes, read_ground_world, both ? both_rows : ground_rows}, sink);
}

} // namespace khaoz::worlddata::tiles::trace

namespace {
using namespace khaoz::worlddata::tiles;
namespace test = khaoz::test;
using test::all_zero;
using test::tile_index;

constexpr std::size_t tile_count = 4096;

/// Soil everywhere and a height of 25 cm on the first corners.
test::region_draft level_soil(std::size_t corners = tile_count) {
    auto body = test::empty_region({0, 0});
    body.planes.front().underlay.emplace(tile_count, std::uint16_t{9});
    body.planes.front().heights.emplace(corners, std::int16_t{25});
    return body;
}

khaoz_tiles_height_request request_at(float world_x, float world_z, std::int32_t plane = 0) {
    return {static_cast<std::uint32_t>(sizeof(khaoz_tiles_height_request)), khaoz_native_abi_version(), world_x,
            world_z, plane};
}

} // namespace

TEST_SUITE("tiles_drawn") {
    TEST_CASE("DrawnHeightDoesNotInterpolateAcrossTheSplit") {
        auto input = test::empty_world();
        auto& plane = input.residents.emplace_back(level_soil()).planes.front();
        std::vector<std::int16_t> heights(tile_count, 25);
        // Tile (2, 2) ties, which cuts it from southwest to northeast. Tile (6, 2) is cut the other way.
        for (const std::size_t x : {2U, 6U}) {
            heights[tile_index(x, 2)] = 0;
            heights[tile_index(x + 1, 2)] = 100;
            heights[tile_index(x, 3)] = 100;
            heights[tile_index(x + 1, 3)] = x == 2 ? std::int16_t{0} : std::int16_t{-100};
        }
        plane.heights.emplace(heights);
        test::product_document document;
        const auto world = document.publish(input);
        struct sample {
            float x, z, drawn, bilinear;
        };
        constexpr std::array samples{
            sample{2.5F, -2.5F, 0.0F, 0.5F},    sample{2.75F, -2.25F, 0.5F, 0.625F},
            sample{6.5F, -2.5F, 1.0F, 0.25F},   sample{6.75F, -2.75F, 0.0F, -0.1875F},
            sample{12.5F, -2.5F, 0.25F, 0.25F}, sample{12.75F, -2.25F, 0.25F, 0.25F},
        };
        const khaoz::fp::FpScope scope;
        for (const auto& [x, z, drawn, bilinear] : samples) {
            CAPTURE(x);
            CAPTURE(z);
            product_outcome outcome;
            const height_request query{x, z, 0};
            const auto height = sample_ground(scope, *world.snapshot, query, outcome);
            CHECK(height.found);
            CHECK(height.metres == drawn);
            CHECK(sample_bilinear(scope, *world.snapshot, query, outcome).metres == bilinear);
            CHECK_FALSE(outcome.failed());
        }
    }

    TEST_CASE("LeastWeightKeepsNanAndOrdersTheZeros") {
        constexpr float unordered = std::numeric_limits<float>::quiet_NaN();
        for (const float other : {0.5F, -std::numeric_limits<float>::infinity()}) {
            CHECK((std::isnan(minimum_f32(unordered, other)) && std::isnan(minimum_f32(other, unordered))));
            CHECK((std::isnan(maximum_f32(unordered, other)) && std::isnan(maximum_f32(other, unordered))));
        }
        CHECK((minimum_f32(-0.25F, 0.5F) == -0.25F && minimum_f32(0.5F, -0.25F) == -0.25F));
        CHECK((maximum_f32(-0.25F, 0.5F) == 0.5F && maximum_f32(0.5F, -0.25F) == 0.5F));
        CHECK((std::signbit(minimum_f32(0.0F, -0.0F)) && std::signbit(minimum_f32(-0.0F, 0.0F))));
        CHECK_FALSE((std::signbit(maximum_f32(0.0F, -0.0F)) || std::signbit(maximum_f32(-0.0F, 0.0F))));
    }

    TEST_CASE("DrawnExportKeepsMissFailureRefusalAndTransportApart") {
        auto input = test::empty_world();
        // Tile (0, 0) has its four corners. Tile (1, 0) misses its northeast one.
        auto& plane = input.residents.emplace_back(level_soil(tile_index(2, 1))).planes.front();
        test::set_tile(plane.underlay, tile_index(0, 1), 0);
        test::product_document document;
        auto world = document.publish_drafted(input);
        auto context = world.context;
        const auto lease = world.lease.token;
        khaoz_tiles_height_result height{};
        khaoz_tiles_product_outcome outcome{};
        khaoz_tiles_refusal refusal{};
        const auto sample = [&](const khaoz_tiles_height_request& request) {
            test::dirty(height, outcome, refusal);
            return test::with_hostile_fp(
                [&] { return khaoz_tiles_sample_ground(lease, &context, &request, &height, &outcome, &refusal); });
        };

        CHECK(sample(request_at(0.5F, -0.5F)) == KHAOZ_OK);
        CHECK((height.found == 1 && height.height_metres == 0.25F));
        CHECK((all_zero(outcome) && all_zero(refusal)));
        constexpr float unordered = std::numeric_limits<float>::quiet_NaN();
        for (const auto& missed : {request_at(0.5F, -1.5F), request_at(0.5F, -0.5F, 1), request_at(0.5F, -0.5F, -1),
                                   request_at(unordered, -0.5F), request_at(0.5F, 0x1p31F + 256.0F)}) {
            CAPTURE(missed.world_x);
            CAPTURE(missed.world_z);
            CAPTURE(missed.plane);
            CHECK(sample(missed) == KHAOZ_OK);
            CHECK((all_zero(height) && all_zero(outcome) && all_zero(refusal)));
        }
        CHECK(sample(request_at(1.5F, -0.5F)) == KHAOZ_OK);
        CHECK(outcome.kind == KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE);
        CHECK((outcome.field == KHAOZ_TILES_OUTCOME_FIELD_HEIGHTS && outcome.index == 66));
        CHECK((all_zero(height) && all_zero(refusal)));

        ++context.expected_lineage;
        CHECK(sample(request_at(0.5F, -0.5F)) == KHAOZ_OK);
        CHECK(refusal.reason == KHAOZ_TILES_WRONG_LINEAGE);
        CHECK((all_zero(height) && all_zero(outcome)));
        --context.expected_lineage;
        REQUIRE(world.lease.release() == KHAOZ_OK);
        CHECK(sample(request_at(0.5F, -0.5F)) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK((all_zero(height) && all_zero(outcome) && all_zero(refusal)));
    }

    TEST_CASE("DrawnExportLeavesSharedStorageAloneAndClearsTheRest") {
        auto input = test::empty_world();
        input.residents = {level_soil()};
        test::product_document document;
        const auto world = document.publish(input);
        test::query::check_storage(khaoz_tiles_sample_ground, world, request_at(0.5F, -0.5F),
                                   khaoz_tiles_height_result{0.25F, 1, {}});
    }
}
