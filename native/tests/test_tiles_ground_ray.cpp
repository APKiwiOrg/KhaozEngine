#include "worlddata/tiles/ground_ray.hpp"

#include "common/fp_scope.hpp"
#include "fp_test_environment.hpp"
#include "tiles_format_replay.hpp"
#include "tiles_inventory.hpp"
#include "tiles_manifest_frame.hpp"
#include "tiles_outcome_rows.hpp"
#include "tiles_product_fixture.hpp"
#include "tiles_world_replay.hpp"
#include "worlddata/tiles/vector_math.hpp"
#include "worldstore_checks.hpp"

#include <array>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <optional>
#include <ostream>
#include <string_view>
#include <vector>

#include <doctest/doctest.h>

namespace khaoz::worlddata::tiles::trace {
namespace {

vec3 read_vector(row_reader& input) {
    const auto x = single(input), y = single(input);
    return {x, y, single(input)};
}

void ray_rows(const fp::FpScope& scope, const version& world, row_reader& input, manifest_frame& rows) {
    const auto origin = read_vector(input), direction = read_vector(input);
    const auto max_metres = single(input);
    product_outcome outcome;
    const auto hit = raycast_ground(scope, world, {integer(input), origin, direction, max_metres}, outcome);
    if (add_failure(rows, outcome))
        return;
    rows.present_row(1, hit.found);
    const auto add = [&](std::uint32_t id, field_type type, auto value) {
        rows.number(id, type, hit.found ? std::optional(value) : std::nullopt);
    };
    add(2, field_type::i32, hit.tile.x);
    add(3, field_type::i32, hit.tile.z);
    add(4, field_type::i32, hit.tile.plane);
    add(5, field_type::f32, hit.point.x);
    add(6, field_type::f32, hit.point.y);
    add(7, field_type::f32, hit.point.z);
    add(8, field_type::f32, hit.distance_metres);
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
region_block soil_on(const std::vector<soil_tile>& soil) {
    auto body = test::empty_region({0, 0});
    auto& underlay = body.planes.front().underlay.emplace(tiles_per_region, std::uint16_t{0});
    for (const auto& [x, z] : soil)
        underlay.at(z * 64 + x) = 9;
    return body;
}

khaoz_tiles_ray_request request_at(const vec3& origin, const vec3& direction, std::int32_t plane = 0) {
    return {static_cast<std::uint32_t>(sizeof(khaoz_tiles_ray_request)),
            KHAOZ_NATIVE_ABI_VERSION,
            plane,
            {origin.x, origin.y, origin.z},
            {direction.x, direction.y, direction.z},
            10.0F};
}

bool is_at(const vec3& point, const vec3& wanted) {
    return point.x == wanted.x && point.y == wanted.y && point.z == wanted.z;
}

/// Where each record of one call lies in an arena, in the order hit, outcome, refusal.
struct placement {
    static constexpr std::size_t context = 0, request = 64, hit = 192, outcome = 256, refusal = 320, bytes = 448,
                                 absent = std::numeric_limits<std::size_t>::max();
    static constexpr std::array<std::size_t, 3> sizes{sizeof(khaoz_tiles_ray_hit), sizeof(khaoz_tiles_product_outcome),
                                                      sizeof(khaoz_tiles_refusal)};

    std::string_view name;
    std::array<std::size_t, 3> records{hit, outcome, refusal};
    std::array<bool, 3> clears{true, true, true};
    std::size_t context_place = context, request_place = request;

    template <class T> static T* place(test::arena& storage, std::size_t offset) {
        return offset == absent ? nullptr : storage.at<T>(offset);
    }

    [[nodiscard]] khaoz_status call(khaoz_worldstore_token lease, test::arena& storage) const {
        return khaoz_tiles_raycast_ground(
            lease, place<khaoz_tiles_read_context>(storage, context_place),
            place<khaoz_tiles_ray_request>(storage, request_place), place<khaoz_tiles_ray_hit>(storage, records[0]),
            place<khaoz_tiles_product_outcome>(storage, records[1]), place<khaoz_tiles_refusal>(storage, records[2]));
    }
};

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
        auto world = document.publish(input);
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
        using at = placement;
        constexpr std::size_t context_end = at::context + sizeof(khaoz_tiles_read_context),
                              request_end = at::request + sizeof(khaoz_tiles_ray_request);
        const std::vector<placement> refused{
            {"hit in the context", {context_end - 4, at::outcome, at::refusal}, {false, true, true}},
            {"outcome in the context", {at::hit, context_end - 4, at::refusal}, {true, false, true}},
            {"refusal in the context", {at::hit, at::outcome, context_end - 8}, {true, true, false}},
            {"hit in the request", {request_end - 4, at::outcome, at::refusal}, {false, true, true}},
            {"outcome in the request", {at::hit, request_end - 4, at::refusal}, {true, false, true}},
            {"refusal in the request", {at::hit, at::outcome, request_end - 8}, {true, true, false}},
            {"hit in the outcome", {at::outcome + at::sizes[1] - 4, at::outcome, at::refusal}, {false, false, true}},
            {"hit in the refusal", {at::refusal + at::sizes[2] - 4, at::outcome, at::refusal}, {false, true, false}},
            {"outcome in the refusal", {at::hit, at::refusal + 24, at::refusal}, {true, false, false}},
            {"misaligned hit", {at::hit + 2, at::outcome, at::refusal}, {false, true, true}},
            {"misaligned outcome", {at::hit, at::outcome + 2, at::refusal}, {true, false, true}},
            {"misaligned refusal", {at::hit, at::outcome, at::refusal + 4}, {true, true, false}},
            {"no hit", {at::absent, at::outcome, at::refusal}, {false, true, true}},
            {"no outcome", {at::hit, at::absent, at::refusal}, {true, false, true}},
            {"no refusal", {at::hit, at::outcome, at::absent}, {true, true, false}},
            {"no context", {at::hit, at::outcome, at::refusal}, {true, true, true}, at::absent},
            {"no request", {at::hit, at::outcome, at::refusal}, {true, true, true}, at::context, at::absent},
        };
        auto input = test::empty_world();
        input.residents = {soil_on({{0, 0}})};
        test::product_document document;
        const auto world = document.publish(input);
        auto context = world.context;
        auto request = request_at({0.5F, 2.0F, -0.5F}, down);
        const auto check = [&](const placement& tried, khaoz_status status) {
            CAPTURE(tried.name);
            test::arena storage(at::bytes);
            storage.put(at::context, context);
            storage.put(at::request, request);
            auto wanted = storage;
            for (std::size_t i = 0; i < tried.records.size(); ++i)
                if (tried.clears.at(i))
                    wanted.clear(tried.records.at(i), at::sizes.at(i));
            if (status == KHAOZ_OK)
                wanted.put(at::hit, khaoz_tiles_ray_hit{{0, 0, 0}, {0.5F, 0.0F, -0.5F}, 2.0F, 1, {}});
            CHECK(tried.call(world.lease.token, storage) == status);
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
}
