#include "worlddata/tiles/walk_queries.hpp"

#include "common/fp_scope.hpp"
#include "fp_test_environment.hpp"
#include "khaoz/khaoz_tiles.h"
#include "tiles_format_replay.hpp"
#include "tiles_held_view.hpp"
#include "tiles_inventory.hpp"
#include "tiles_manifest_frame.hpp"
#include "tiles_outcome_rows.hpp"
#include "tiles_product_fixture.hpp"
#include "tiles_query_rows.hpp"
#include "tiles_query_storage.hpp"
#include "tiles_walk_fixture.hpp"
#include "tiles_world_replay.hpp"
#include "worldstore_checks.hpp"

#include <cstddef>
#include <cstdint>
#include <limits>
#include <optional>
#include <ostream>
#include <utility>
#include <vector>

#include <doctest/doctest.h>

namespace khaoz::worlddata::tiles::trace {
namespace {

void sample_rows(const fp::FpScope& scope, const version& world, row_reader& input, manifest_frame& rows) {
    product_outcome outcome;
    const auto height = sample_walk_surface(scope, world, read_height_request(input), outcome);
    if (!add_failure(rows, outcome))
        add_height(rows, height);
}

void landing_rows(const fp::FpScope& scope, const version& world, row_reader& input, manifest_frame& rows) {
    product_outcome outcome;
    const auto hit = raycast_walk_surface(scope, world, read_ray_request(input), outcome);
    if (!add_failure(rows, outcome))
        add_hit(rows, hit);
}

} // namespace

void replay_walk(const tile_command& step, row_sink& sink) {
    row_reader input(step.input.payload);
    const auto operation = input.word();
    const bool sample = operation == 2;
    REQUIRE((sample || operation == 3));
    REQUIRE(inventory_member(step.entry, "operation").string() ==
            (sample ? "sample-walk-surface" : "raycast-walk-surface"));
    replay_worlds(step, input, {ground_world_bytes + 4, read_walk_world, sample ? sample_rows : landing_rows}, sink);
}

} // namespace khaoz::worlddata::tiles::trace

namespace {
using namespace khaoz::worlddata::tiles;
namespace test = khaoz::test;
using namespace test::walk;
using test::all_zero;
using test::catalog_world;
using test::stored_object;
using test::query::query_export;

constexpr region_coord home{0, 0};
constexpr vec3 down{0.0F, -1.0F, 0.0F};
constexpr float not_a_number = std::numeric_limits<float>::quiet_NaN();

/// A region whose last stored height is its corner (1, 1).
test::region_draft ending_early(region_coord coord, std::vector<region_object> objects) {
    auto body = level(coord, 100, std::move(objects));
    body.planes.front().heights.emplace(66, std::int16_t{100});
    return body;
}

khaoz_tiles_height_request height_at(float world_x, float world_z, std::int32_t plane = 0) {
    return {static_cast<std::uint32_t>(sizeof(khaoz_tiles_height_request)), khaoz_native_abi_version(), world_x,
            world_z, plane};
}

khaoz_tiles_ray_request ray_from(const vec3& origin, const vec3& direction, std::int32_t plane = 0) {
    return {static_cast<std::uint32_t>(sizeof(khaoz_tiles_ray_request)),
            khaoz_native_abi_version(),
            plane,
            {origin.x, origin.y, origin.z},
            {direction.x, direction.y, direction.z},
            10.0F};
}

/// The good request has the given result. One needs a height that is not stored.
template <class Request, class Result> struct query_cases {
    Request good;
    Result result;
    std::vector<Request> missed;
    Request short_of_heights;
};

template <class Request, class Result>
void check_answers(query_export<Request, Result> call, test::product_publication world,
                   const query_cases<Request, Result>& cases) {
    auto context = world.context;
    Result result{};
    khaoz_tiles_product_outcome outcome{};
    khaoz_tiles_refusal refusal{};
    const auto ask = [&](const Request& request) {
        test::dirty(result, outcome, refusal);
        return test::with_hostile_fp(
            [&] { return call(world.lease.token, &context, &request, &result, &outcome, &refusal); });
    };
    CHECK(ask(cases.good) == KHAOZ_OK);
    CHECK(test::same_bytes(result, cases.result));
    CHECK((all_zero(outcome) && all_zero(refusal)));
    for (std::size_t i = 0; i < cases.missed.size(); ++i) {
        CAPTURE(i);
        CHECK(ask(cases.missed.at(i)) == KHAOZ_OK);
        CHECK((all_zero(result) && all_zero(outcome) && all_zero(refusal)));
    }
    CHECK(ask(cases.short_of_heights) == KHAOZ_OK);
    CHECK((outcome.kind == KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE &&
           outcome.field == KHAOZ_TILES_OUTCOME_FIELD_HEIGHTS && outcome.rx == 2 && outcome.index == 66));
    CHECK((all_zero(result) && all_zero(refusal)));
    const auto refused = [&](khaoz_tiles_admission_reason reason) {
        CHECK(ask(cases.good) == KHAOZ_OK);
        test::check_reason(refusal, reason);
        CHECK((all_zero(result) && all_zero(outcome)));
    };
    ++context.expected_lineage;
    refused(KHAOZ_TILES_WRONG_LINEAGE);
    --context.expected_lineage;
    ++context.expected_binding;
    refused(KHAOZ_TILES_WRONG_BINDING);
    --context.expected_binding;
    REQUIRE(world.lease.release() == KHAOZ_OK);
    CHECK(ask(cases.good) == KHAOZ_ERROR_STALE_HANDLE);
    CHECK((all_zero(result) && all_zero(outcome) && all_zero(refusal)));
}

/// A deck at 1.5 metres on tile (10, 10), and one on tile (129, 0) over heights that end early.
test::product_input export_world() {
    return catalog_world({level(home, 100, {stored_object("deck", {10, 10, 0})}),
                          ending_early({2, 0}, {stored_object("deck", {129, 0, 0})})},
                         {walkable("deck", {1, 1}, slots{deck(0.5F)})});
}

constexpr khaoz_tiles_height_result deck_height{1.5F, 1, {}};
constexpr khaoz_tiles_ray_hit deck_hit{{10, 10, 0}, {10.5F, 1.5F, -10.5F}, 3.5F, 1, {}};

} // namespace

TEST_SUITE("tiles_walk") {
    TEST_CASE("WalkExportsKeepMissFailureRefusalAndTransportApart") {
        test::product_document document;
        constexpr vec3 above{10.5F, 5.0F, -10.5F}, aside{20.5F, 5.0F, -10.5F};
        auto no_limit = ray_from(above, down);
        no_limit.max_metres = not_a_number;
        check_answers(khaoz_tiles_sample_walk_surface, document.publish_drafted(export_world()),
                      query_cases<khaoz_tiles_height_request, khaoz_tiles_height_result>{
                          height_at(10.5F, -10.5F),
                          deck_height,
                          {height_at(20.5F, -10.5F), height_at(10.5F, -10.5F, 1), height_at(10.5F, -10.5F, -1),
                           height_at(not_a_number, -10.5F)},
                          height_at(129.5F, -0.5F)});
        check_answers(khaoz_tiles_raycast_walk_surface, document.publish_drafted(export_world()),
                      query_cases<khaoz_tiles_ray_request, khaoz_tiles_ray_hit>{
                          ray_from(above, down),
                          deck_hit,
                          {ray_from(aside, down), ray_from(above, {0.0F, 1.0F, 0.0F}),
                           ray_from(above, {0.0F, 0.0F, 0.0F}), ray_from(above, down, 1), no_limit},
                          ray_from({129.5F, 5.0F, -0.5F}, down)});
    }

    TEST_CASE("WalkRayKeepsTheDeckInANegativeRegion") {
        test::product_document document;
        const auto world =
            document.publish(catalog_world({level({-1, -1}, 100, {stored_object("deck", {-54, -54, 0})})},
                                           {walkable("deck", {1, 1}, slots{deck(0.5F)})}));
        const auto request = ray_from({-53.5F, 5.0F, 53.5F}, down);
        khaoz_tiles_ray_hit hit{};
        khaoz_tiles_product_outcome outcome{};
        khaoz_tiles_refusal refusal{};
        REQUIRE(khaoz_tiles_raycast_walk_surface(world.lease.token, &world.context, &request, &hit, &outcome,
                                                 &refusal) == KHAOZ_OK);
        constexpr khaoz_tiles_ray_hit expected{{-54, -54, 0}, {-53.5F, 1.5F, 53.5F}, 3.5F, 1, {}};
        CHECK(test::same_bytes(hit, expected));
        CHECK((all_zero(outcome) && all_zero(refusal)));
    }

    TEST_CASE("WalkExportsLeaveSharedStorageAloneAndClearTheRest") {
        test::product_document document;
        const auto world = document.publish_drafted(export_world());
        test::query::check_storage(khaoz_tiles_sample_walk_surface, world, height_at(10.5F, -10.5F), deck_height);
        test::query::check_storage(khaoz_tiles_raycast_walk_surface, world, ray_from({10.5F, 5.0F, -10.5F}, down),
                                   deck_hit);
    }

    TEST_CASE("ABodyNeedsACatalogOnlyForWalkSurfaces") {
        test::product_document document;
        const auto world = document.publish_drafted(export_world());
        auto without_catalog = world.context;
        without_catalog.expected_binding = 0;
        const auto full = test::hold(world, world.context), bare = test::hold(world, without_catalog);
        float height = 0.0F;
        khaoz_tiles_product_outcome outcome{};
        const auto ask = [&](const void* view, std::uint8_t with_walk) {
            test::dirty(height, outcome);
            const auto status = khaoz_tiles_query_body_height(view, 0, {10.5F, -10.5F}, with_walk, &height, &outcome);
            CHECK(all_zero(outcome));
            return status;
        };
        CHECK(ask(full.get(), 1) == KHAOZ_OK);
        CHECK(height == 1.5F);
        CHECK(ask(bare.get(), 0) == KHAOZ_OK);
        CHECK(height == 1.0F);
        CHECK(ask(bare.get(), 1) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(height == 0.0F);
    }
}
