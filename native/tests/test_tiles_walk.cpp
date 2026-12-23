#include "worlddata/tiles/walk_queries.hpp"

#include "common/fp_scope.hpp"
#include "fp_test_environment.hpp"
#include "khaoz/khaoz_tiles.h"
#include "tiles_format_replay.hpp"
#include "tiles_inventory.hpp"
#include "tiles_manifest_frame.hpp"
#include "tiles_outcome_rows.hpp"
#include "tiles_product_fixture.hpp"
#include "tiles_query_rows.hpp"
#include "tiles_walk_fixture.hpp"
#include "tiles_world_replay.hpp"
#include "worlddata/tiles/walk_rows.hpp"
#include "worldstore_checks.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <optional>
#include <ostream>
#include <span>
#include <string>
#include <string_view>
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

constexpr region_coord home{0, 0};
constexpr vec3 down{0.0F, -1.0F, 0.0F};
constexpr float infinite = std::numeric_limits<float>::infinity(),
                not_a_number = std::numeric_limits<float>::quiet_NaN();

region_object post(std::int64_t id, std::string key, tile_coord tile) {
    auto object = stored_object(std::move(key), tile);
    object.id = id;
    return object;
}

/// A region whose last stored height is its corner (1, 1).
region_block ending_early(region_coord coord, std::vector<std::optional<region_object>> objects) {
    auto body = level(coord, 100, std::move(objects));
    body.planes.front().heights.emplace(66, std::int16_t{100});
    return body;
}

khaoz_tiles_height_request height_at(float world_x, float world_z, std::int32_t plane = 0) {
    return {static_cast<std::uint32_t>(sizeof(khaoz_tiles_height_request)), KHAOZ_NATIVE_ABI_VERSION, world_x, world_z,
            plane};
}

khaoz_tiles_ray_request ray_from(const vec3& origin, const vec3& direction, std::int32_t plane = 0) {
    return {static_cast<std::uint32_t>(sizeof(khaoz_tiles_ray_request)),
            KHAOZ_NATIVE_ABI_VERSION,
            plane,
            {origin.x, origin.y, origin.z},
            {direction.x, direction.y, direction.z},
            10.0F};
}

template <class Request, class Result>
using query_export = khaoz_status(KHAOZ_CALL*)(khaoz_worldstore_token, const khaoz_tiles_read_context*, const Request*,
                                               Result*, khaoz_tiles_product_outcome*, khaoz_tiles_refusal*);

/// The good request has the given result. The broken one needs a height that is not stored.
template <class Request, class Result> struct query_cases {
    Request good;
    Result result;
    std::vector<Request> missed;
    Request broken;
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
    CHECK(std::ranges::equal(std::as_bytes(std::span(&result, 1)), std::as_bytes(std::span(&cases.result, 1))));
    CHECK((all_zero(outcome) && all_zero(refusal)));
    for (std::size_t i = 0; i < cases.missed.size(); ++i) {
        CAPTURE(i);
        CHECK(ask(cases.missed.at(i)) == KHAOZ_OK);
        CHECK((all_zero(result) && all_zero(outcome) && all_zero(refusal)));
    }
    CHECK(ask(cases.broken) == KHAOZ_OK);
    CHECK((outcome.kind == KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE &&
           outcome.field == KHAOZ_TILES_OUTCOME_FIELD_HEIGHTS && outcome.rx == 2 && outcome.index == 66));
    CHECK((all_zero(result) && all_zero(refusal)));

    const auto refused = [&](khaoz_tiles_admission_reason reason) {
        CHECK(ask(cases.good) == KHAOZ_OK);
        CHECK((refusal.reason == reason && all_zero(result) && all_zero(outcome)));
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

/// Where each argument of one call lies in an arena. The records are the result, the outcome and the refusal.
struct call_storage {
    static constexpr std::size_t context = 0, request = 64, result = 192, outcome = 256, refusal = 320, bytes = 384,
                                 absent = std::numeric_limits<std::size_t>::max();

    std::string_view name;
    std::array<std::size_t, 3> records{result, outcome, refusal};
    std::array<bool, 3> clears{true, true, true};
    std::size_t context_place = context, request_place = request;

    template <class T> static T* place(test::arena& storage, std::size_t offset) {
        return offset == absent ? nullptr : storage.at<T>(offset);
    }
};

template <class Request, class Result>
void check_storage(query_export<Request, Result> call, const test::product_publication& world, Request request,
                   const Result& result) {
    using at = call_storage;
    constexpr std::array<std::size_t, 3> sizes{sizeof(Result), sizeof(khaoz_tiles_product_outcome),
                                               sizeof(khaoz_tiles_refusal)};
    constexpr std::size_t context_end = at::context + sizeof(khaoz_tiles_read_context),
                          request_end = at::request + sizeof(Request), last_eight = (request_end - 1) / 8 * 8;
    const std::vector<call_storage> refused{
        {"result in the context", {context_end - 4, at::outcome, at::refusal}, {false, true, true}},
        {"outcome in the context", {at::result, context_end - 4, at::refusal}, {true, false, true}},
        {"refusal in the context", {at::result, at::outcome, context_end - 8}, {true, true, false}},
        {"result in the request", {request_end - 4, at::outcome, at::refusal}, {false, true, true}},
        {"outcome in the request", {at::result, request_end - 4, at::refusal}, {true, false, true}},
        {"refusal in the request", {at::result, at::outcome, last_eight}, {true, true, false}},
        {"result in the outcome", {at::outcome + sizes[1] - 4, at::outcome, at::refusal}, {false, false, true}},
        {"result in the refusal", {at::refusal + sizes[2] - 4, at::outcome, at::refusal}, {false, true, false}},
        {"outcome in the refusal", {at::result, at::refusal + 24, at::refusal}, {true, false, false}},
        {"misaligned result", {at::result + 2, at::outcome, at::refusal}, {false, true, true}},
        {"misaligned outcome", {at::result, at::outcome + 2, at::refusal}, {true, false, true}},
        {"misaligned refusal", {at::result, at::outcome, at::refusal + 4}, {true, true, false}},
        {"no result", {at::absent, at::outcome, at::refusal}, {false, true, true}},
        {"no outcome", {at::result, at::absent, at::refusal}, {true, false, true}},
        {"no refusal", {at::result, at::outcome, at::absent}, {true, true, false}},
        {"no context", {at::result, at::outcome, at::refusal}, {true, true, true}, at::absent},
        {"no request", {at::result, at::outcome, at::refusal}, {true, true, true}, at::context, at::absent},
    };
    auto context = world.context;
    const auto check = [&](const call_storage& tried, khaoz_status status) {
        CAPTURE(tried.name);
        test::arena storage(at::bytes);
        storage.put(at::context, context);
        storage.put(at::request, request);
        auto wanted = storage;
        for (std::size_t i = 0; i < sizes.size(); ++i)
            if (tried.clears.at(i))
                wanted.clear(tried.records.at(i), sizes.at(i));
        if (status == KHAOZ_OK)
            wanted.put(at::result, result);
        CHECK(call(world.lease.token, at::place<khaoz_tiles_read_context>(storage, tried.context_place),
                   at::place<Request>(storage, tried.request_place), at::place<Result>(storage, tried.records[0]),
                   at::place<khaoz_tiles_product_outcome>(storage, tried.records[1]),
                   at::place<khaoz_tiles_refusal>(storage, tried.records[2])) == status);
        CHECK((storage.bytes() == wanted.bytes()));
    };
    check({"apart"}, KHAOZ_OK);
    for (const auto& tried : refused)
        check(tried, KHAOZ_ERROR_INVALID_ARGUMENT);
    --request.byte_size;
    check({"short request"}, KHAOZ_ERROR_INVALID_ARGUMENT);
    ++request.byte_size;
    ++request.abi_version;
    check({"other ABI version"}, KHAOZ_ERROR_UNSUPPORTED);
    --request.abi_version;
    --context.byte_size;
    check({"short context"}, KHAOZ_ERROR_INVALID_ARGUMENT);
}

/// A deck at 1.5 metres on tile (10, 10), and one on tile (129, 0) over heights that end early.
test::product_input export_world() {
    return world_of(
        {level(home, 100, {post(1, "deck", {10, 10, 0})}), ending_early({2, 0}, {post(2, "deck", {129, 0, 0})})},
        {walkable("deck", {1, 1}, slots{deck(0.5F)})});
}

constexpr khaoz_tiles_height_result deck_height{1.5F, 1, {}};
constexpr khaoz_tiles_ray_hit deck_hit{{10, 10, 0}, {10.5F, 1.5F, -10.5F}, 3.5F, 1, {}};

} // namespace

TEST_SUITE("tiles_walk") {
    TEST_CASE("WalkRayKeepsTheNearestCoveredPoint") {
        test::product_document document;
        const auto world = document.publish(
            world_of({level(home, 50,
                            {post(9, "low", {10, 10, 0}), post(2, "high", {10, 10, 0}), post(7, "high", {14, 10, 0}),
                             post(3, "low", {14, 10, 0}), post(5, "low", {18, 10, 0}), post(8, "low", {22, 10, 0}),
                             post(4, "low", {22, 10, 0})})},
                     {walkable("low", {1, 1}, slots{deck(1.0F)}), walkable("high", {1, 1}, slots{deck(3.0F)})}));
        const khaoz::fp::FpScope scope;
        product_outcome outcome;
        struct landing {
            std::int32_t tile_x;
            float distance;
        };
        for (const float limit : {10.0F, infinite})
            for (const auto& [tile_x, distance] :
                 {landing{10, 6.5F}, landing{14, 6.5F}, landing{18, 8.5F}, landing{22, 8.5F}}) {
                CAPTURE(limit);
                CAPTURE(tile_x);
                const float x = static_cast<float>(tile_x) + 0.5F;
                const auto hit =
                    raycast_walk_surface(scope, *world.snapshot, {0, {x, 10.0F, -10.5F}, down, limit}, outcome);
                CHECK((hit.found && hit.distance_metres == distance));
                CHECK((hit.tile.x == tile_x && hit.tile.z == 10 && hit.tile.plane == 0));
                CHECK((hit.point.x == x && hit.point.y == 10.0F - distance && hit.point.z == -10.5F));
            }

        // A hit names no object, so only the rows tell which of two equal decks comes first.
        const auto rows = build_walk_rows(scope, *world.snapshot, home, 0, outcome).surfaces;
        std::vector<std::int64_t> ids;
        ids.reserve(rows.size());
        for (const auto& row : rows)
            ids.push_back(row.object_id);
        REQUIRE((ids == std::vector<std::int64_t>{9, 2, 7, 3, 5, 8, 4}));
        CHECK((rows[5].top_y == 1.5F && rows[6].top_y == 1.5F));
        CHECK_FALSE(outcome.failed());
    }

    TEST_CASE("EachQueryReadsInItsOwnOrderAndOnlyWhatItNeeds") {
        constexpr region_coord east{1, 0};
        test::product_document document;
        // The eastern region is captured first and comes last by coordinates.
        const auto world = document.publish(world_of({ending_early(east, {post(1, "deck", {65, 0, 0})}),
                                                      level(home, 100, {post(2, "deck", {10, 10, 0}), std::nullopt})},
                                                     {walkable("deck", {1, 1}, slots{deck(0.5F)})}));
        const khaoz::fp::FpScope scope;
        const auto sampled = [&](float x) {
            product_outcome outcome;
            CHECK_FALSE(sample_walk_surface(scope, *world.snapshot, {x, -0.5F, 0}, outcome).found);
            return outcome;
        };
        const auto cast = [&](float x) {
            product_outcome outcome;
            CHECK_FALSE(
                raycast_walk_surface(scope, *world.snapshot, {0, {x, 5.0F, -0.5F}, down, 10.0F}, outcome).found);
            return outcome;
        };
        const product_outcome short_heights{KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE,
                                            KHAOZ_TILES_PARAMETER_NONE,
                                            KHAOZ_TILES_OUTCOME_FIELD_HEIGHTS,
                                            east,
                                            0,
                                            66};
        const product_outcome null_object{KHAOZ_TILES_OUTCOME_NULL_REFERENCE,
                                          KHAOZ_TILES_PARAMETER_NONE,
                                          KHAOZ_TILES_OUTCOME_FIELD_OBJECTS,
                                          home,
                                          std::nullopt,
                                          1};
        // Both failures are within reach of the eastern deck, and the first region decides.
        CHECK((cast(65.5F) == short_heights));
        CHECK((sampled(65.5F) == null_object));
        // No deck covers this point, so only the ray needs the ground under one.
        CHECK((cast(67.5F) == short_heights));
        CHECK_FALSE(sampled(67.5F).failed());
        CHECK((cast(20.5F) == null_object));
    }

    TEST_CASE("WalkExportsKeepMissFailureRefusalAndTransportApart") {
        test::product_document document;
        constexpr vec3 above{10.5F, 5.0F, -10.5F}, aside{20.5F, 5.0F, -10.5F};
        auto unlimited = ray_from(above, down);
        unlimited.max_metres = not_a_number;
        check_answers(khaoz_tiles_sample_walk_surface, document.publish(export_world()),
                      query_cases<khaoz_tiles_height_request, khaoz_tiles_height_result>{
                          height_at(10.5F, -10.5F),
                          deck_height,
                          {height_at(20.5F, -10.5F), height_at(10.5F, -10.5F, 1), height_at(10.5F, -10.5F, -1),
                           height_at(not_a_number, -10.5F)},
                          height_at(129.5F, -0.5F)});
        check_answers(khaoz_tiles_raycast_walk_surface, document.publish(export_world()),
                      query_cases<khaoz_tiles_ray_request, khaoz_tiles_ray_hit>{
                          ray_from(above, down),
                          deck_hit,
                          {ray_from(aside, down), ray_from(above, {0.0F, 1.0F, 0.0F}),
                           ray_from(above, {0.0F, 0.0F, 0.0F}), ray_from(above, down, 1), unlimited},
                          ray_from({129.5F, 5.0F, -0.5F}, down)});
    }

    TEST_CASE("WalkExportsLeaveSharedStorageAloneAndClearTheRest") {
        test::product_document document;
        const auto world = document.publish(export_world());
        check_storage(khaoz_tiles_sample_walk_surface, world, height_at(10.5F, -10.5F), deck_height);
        check_storage(khaoz_tiles_raycast_walk_surface, world, ray_from({10.5F, 5.0F, -10.5F}, down), deck_hit);
    }
}
