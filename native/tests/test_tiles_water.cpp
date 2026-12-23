#include "worlddata/tiles/water_bodies.hpp"

#include "common/fp_scope.hpp"
#include "fp_test_environment.hpp"
#include "khaoz/khaoz_tiles.h"
#include "tiles_format_replay.hpp"
#include "tiles_ground_checks.hpp"
#include "tiles_inventory.hpp"
#include "tiles_manifest_frame.hpp"
#include "tiles_outcome_rows.hpp"
#include "tiles_product_fixture.hpp"
#include "tiles_storage_checks.hpp"
#include "tiles_water_fixture.hpp"
#include "tiles_world_replay.hpp"
#include "worldstore_checks.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <optional>
#include <ostream>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

#include <doctest/doctest.h>

namespace khaoz::worlddata::tiles::trace {
namespace {

/// A world of the cell steps, then its materials and its unloaded regions.
test::product_input read_water_world(row_reader& input) {
    auto world = read_ground_world(input);
    auto& materials = world.catalog.emplace().materials;
    for (auto left = input.count(12); left > 0; --left) {
        auto& row = materials.emplace_back();
        row.key = static_cast<std::uint16_t>(input.word());
        row.id = static_cast<std::uint16_t>(input.word());
        row.kind = static_cast<material_kind>(integer(input));
        row.source_name = std::string("water");
    }
    auto& unloaded = world.header.regions.emplace();
    for (auto left = input.count(8); left > 0; --left) {
        const auto rx = integer(input), rz = integer(input);
        unloaded.emplace_back(manifest_region{rx, rz, std::string("AbC")});
    }
    return world;
}

void tile_rows(const fp::FpScope&, const version& world, row_reader& input, manifest_frame& rows) {
    const auto x = integer(input), z = integer(input), plane = integer(input);
    product_outcome outcome;
    const bool water = is_water(world, {x, z, plane}, outcome);
    if (!add_failure(rows, outcome))
        rows.present_row(1, water);
}

void body_rows(const fp::FpScope& scope, const version& world, row_reader& input, manifest_frame& rows) {
    const auto rx = integer(input), rz = integer(input), plane = integer(input);
    product_outcome outcome;
    const auto product = collect_water(scope, world, {rx, rz}, plane, outcome);
    if (add_failure(rows, outcome)) {
        CHECK((product.bodies.empty() && product.rectangles.empty()));
        return;
    }
    add_water(rows, product,
              [&](const water_body& body) { rows.number(9, field_type::f32, std::optional(body.surface_y_metres)); });
}

} // namespace

void replay_water(const tile_command& step, row_sink& sink) {
    row_reader input(step.input.payload);
    const bool tiles = input.word() == 2;
    REQUIRE(inventory_member(step.entry, "operation").string() == (tiles ? "is-water" : "read-water"));
    replay_worlds(step, input, {ground_world_bytes + 8, read_water_world, tiles ? tile_rows : body_rows}, sink);
}

} // namespace khaoz::worlddata::tiles::trace

namespace {
using namespace khaoz::worlddata::tiles;
namespace test = khaoz::test;
using body_record = khaoz_tiles_water_body;
using rectangle_record = khaoz_tiles_water_rectangle;
using test::absent;
using test::all_zero;
using test::place_in;
using test::tile_index;

constexpr std::size_t tile_count = 4096;
constexpr region_coord home{1, -1}, broken{3, 0};

/// Water on the listed tiles, void elsewhere and level ground at one metre.
region_block pools_at(region_coord coord, const std::vector<std::size_t>& tiles) {
    auto body = test::empty_region(coord);
    auto& plane = body.planes.front();
    plane.heights.emplace(tile_count, std::int16_t{100});
    auto& underlay = plane.underlay.emplace(tile_count, std::uint16_t{0});
    for (const auto tile : tiles)
        underlay.at(tile) = 4;
    return body;
}

test::product_input water_world(std::vector<region_block> residents) {
    auto input = test::empty_world();
    input.residents = std::move(residents);
    input.catalog = test::world_catalog();
    return input;
}

/// A pool of two rectangles before a higher one of a single tile, and a region whose settings end before its water.
test::product_input two_pool_world() {
    auto pools = pools_at(home, {tile_index(1, 2), tile_index(2, 2), tile_index(1, 3), tile_index(6, 3)});
    pools.planes.front().heights.emplace(tile_count, std::int16_t{100}).at(tile_index(7, 4)) = 187;
    auto cut = pools_at(broken, {tile_index(5, 0), tile_index(1, 2)});
    cut.planes.front().settings.emplace(5, std::uint8_t{0});
    return water_world({std::move(pools), std::move(cut)});
}
const std::vector<body_record>& pool_bodies() {
    static const std::vector<body_record> bodies{{0.98F, 0, 2, 1, {}}, {1.85F, 2, 1, 1, {}}};
    return bodies;
}
const std::vector<rectangle_record>& pool_rectangles() {
    static const std::vector<rectangle_record> rectangles{{65, -62, 2, 1}, {65, -61, 1, 1}, {70, -61, 1, 1}};
    return rectangles;
}

/// The lease and the context of a call, which a test can change apart from their publication.
struct water_source {
    khaoz_worldstore_token lease;
    khaoz_tiles_read_context context;
};

struct bodies_read : test::water_arrays {
    khaoz_status status = KHAOZ_OK;
    khaoz_tiles_water_counts counts{};
    khaoz_tiles_product_outcome outcome{};
    khaoz_tiles_refusal refusal{};

    [[nodiscard]] bool counted(const khaoz_tiles_water_counts& wanted) const {
        return test::same_bytes(counts, wanted) && all_zero(outcome) && all_zero(refusal);
    }
};

bodies_read read_bodies(const water_source& source, region_coord region, test::water_room room) {
    bodies_read read;
    const auto buffers = read.prepare(room);
    test::dirty(read.counts, read.outcome, read.refusal);
    read.status = test::with_hostile_fp([&] {
        return khaoz_tiles_read_water(source.lease, &source.context, {region.rx, region.rz}, 0, &buffers, &read.counts,
                                      &read.outcome, &read.refusal);
    });
    return read;
}

struct tile_read {
    khaoz_status status;
    std::uint8_t water;
    khaoz_tiles_product_outcome outcome;
    khaoz_tiles_refusal refusal;
};

tile_read read_tile(const water_source& source, tile_coord tile) {
    tile_read read;
    test::dirty(read.water, read.outcome, read.refusal);
    read.status = test::with_hostile_fp([&] {
        return khaoz_tiles_is_water(source.lease, &source.context, {tile.x, tile.z, tile.plane}, &read.water,
                                    &read.outcome, &read.refusal);
    });
    return read;
}

struct tile_call {
    static constexpr std::size_t context = 0, water = 64, outcome = 128, refusal = 192, bytes = 320;
    static constexpr std::array sizes{sizeof(std::uint8_t), sizeof(khaoz_tiles_product_outcome),
                                      sizeof(khaoz_tiles_refusal)};

    std::string_view name;
    std::array<std::size_t, 3> records{water, outcome, refusal};
    std::array<bool, 3> clears{true, true, true};
    std::size_t context_place = context;

    [[nodiscard]] khaoz_status call(khaoz_worldstore_token lease, test::arena& storage) const {
        return khaoz_tiles_is_water(lease, place_in<khaoz_tiles_read_context>(storage, context_place), {65, -62, 0},
                                    place_in<std::uint8_t>(storage, records[0]),
                                    place_in<khaoz_tiles_product_outcome>(storage, records[1]),
                                    place_in<khaoz_tiles_refusal>(storage, records[2]));
    }
};

struct bodies_call {
    static constexpr test::water_room room{2, 3};
    static constexpr std::size_t context = 0, input = 64, bodies = 128, rectangles = 192, counts = 320, outcome = 400,
                                 refusal = 480, bytes = 640;
    static constexpr std::array sizes{sizeof(khaoz_tiles_water_counts), sizeof(khaoz_tiles_product_outcome),
                                      sizeof(khaoz_tiles_refusal)};

    std::string_view name;
    std::array<std::size_t, 3> records{counts, outcome, refusal};
    std::array<bool, 3> clears{true, true, true};
    std::size_t context_place = context, input_place = input, bodies_place = bodies, rectangles_place = rectangles;

    [[nodiscard]] khaoz_status call(khaoz_worldstore_token lease, test::arena& storage) const {
        return khaoz_tiles_read_water(lease, place_in<khaoz_tiles_read_context>(storage, context_place),
                                      {home.rx, home.rz}, 0, place_in<khaoz_tiles_water_buffers>(storage, input_place),
                                      place_in<khaoz_tiles_water_counts>(storage, records[0]),
                                      place_in<khaoz_tiles_product_outcome>(storage, records[1]),
                                      place_in<khaoz_tiles_refusal>(storage, records[2]));
    }
};

} // namespace

TEST_SUITE("tiles_water") {
    TEST_CASE("RimTracksUnloadedNeighborOnANewLease") {
        constexpr region_coord south{-2, 3}, north{-2, 4};
        auto input = water_world({pools_at(south, {tile_index(20, 30), tile_index(20, 63)})});
        test::product_document document;
        const auto alone = document.publish(input);
        auto& beyond = input.residents.emplace_back(test::empty_region(north));
        beyond.planes.front().heights.emplace(tile_count, std::int16_t{-100})[tile_index(21, 0)] = 187;
        const auto joined = document.publish(input);
        input.residents.pop_back();
        input.header.regions.emplace().emplace_back(manifest_region{north.rx, north.rz, std::string("AbC")});
        const auto unloaded = document.publish(input);

        const auto check = [&](std::string_view name, const test::product_publication& world, float seam_y) {
            CAPTURE(name);
            const auto read = read_bodies({world.lease.token, world.context}, south, {2, 2});
            CHECK(read.status == KHAOZ_OK);
            CHECK(read.counted({2, 2, 2, 2}));
            CHECK(read.starts_with({{0.98F, 0, 1, 1, {}}}, {{-108, 222, 1, 1}, {-108, 255, 1, 1}}));
            CHECK(read.bodies.back().surface_y_metres == seam_y);
        };
        check("without the north region", alone, 0.98F);
        check("with it", joined, 1.85F);
        check("after it unloads", unloaded, 0.98F);
    }

    TEST_CASE("WaterExportsKeepCapacityFailureAndRefusalApart") {
        test::product_document document;
        auto world = document.publish(two_pool_world());
        water_source source{world.lease.token, world.context};
        for (const auto room : {test::water_room{0, 0}, test::water_room{1, 3}, test::water_room{2, 2}}) {
            CAPTURE(room.bodies);
            CAPTURE(room.rectangles);
            const auto read = read_bodies(source, home, room);
            CHECK(read.status == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
            CHECK((read.counted({0, 2, 0, 3}) && read.untouched()));
        }
        const auto wide = read_bodies(source, home, {4, 5});
        CHECK(wide.status == KHAOZ_OK);
        CHECK(wide.counted({2, 2, 3, 3}));
        CHECK((wide.starts_with(pool_bodies(), pool_rectangles()) && wide.untouched(2, 3)));
        const auto nothing = read_bodies(source, {9, 9}, {0, 0});
        CHECK(nothing.status == KHAOZ_OK);
        CHECK(nothing.counted({}));

        const auto failed = read_bodies(source, broken, {1, 1});
        const auto failed_tile = read_tile(source, {197, 0, 0});
        CHECK((failed.status == KHAOZ_OK && failed_tile.status == KHAOZ_OK));
        CHECK((failed.outcome.field == KHAOZ_TILES_OUTCOME_FIELD_SETTINGS && failed.outcome.rx == broken.rx &&
               failed.outcome.index == 5));
        CHECK(test::same_bytes(failed.outcome, failed_tile.outcome));
        CHECK((failed.untouched() && all_zero(failed.counts) && all_zero(failed.refusal)));
        CHECK((failed_tile.water == 0 && all_zero(failed_tile.refusal)));

        const auto refused = [&](khaoz_status status) {
            const auto read = read_bodies(source, home, {2, 3});
            const auto tile = read_tile(source, {65, -62, 0});
            CHECK((read.status == status && tile.status == status));
            CHECK((read.untouched() && all_zero(read.counts) && all_zero(read.outcome)));
            CHECK((tile.water == 0 && all_zero(tile.outcome) && test::same_bytes(tile.refusal, read.refusal)));
            return read.refusal;
        };
        ++source.context.expected_binding;
        test::check_reason(refused(KHAOZ_OK), KHAOZ_TILES_WRONG_BINDING);
        --source.context.expected_binding;
        --source.context.byte_size;
        CHECK(all_zero(refused(KHAOZ_ERROR_INVALID_ARGUMENT)));
        ++source.context.byte_size;
        REQUIRE(world.lease.release() == KHAOZ_OK);
        CHECK(all_zero(refused(KHAOZ_ERROR_STALE_HANDLE)));
    }

    TEST_CASE("WaterExportsLeaveSharedStorageAloneAndClearTheRest") {
        test::product_document document;
        const auto world = document.publish(two_pool_world());
        constexpr std::size_t context_end = sizeof(khaoz_tiles_read_context);
        const auto ask = [&](const tile_call& tried, khaoz_status status) {
            test::check_storage(world, tried, status, [&](test::arena& storage, bool result) {
                if (result)
                    storage.put(tile_call::water, std::uint8_t{1});
            });
        };
        ask({"apart"}, KHAOZ_OK);
        for (const auto& tried : test::refused_calls<tile_call>({context_end - 8}))
            ask(tried, KHAOZ_ERROR_INVALID_ARGUMENT);

        using at = bodies_call;
        constexpr std::size_t input_end = at::input + sizeof(khaoz_tiles_water_buffers),
                              bodies_end = at::bodies + at::room.bodies * sizeof(body_record),
                              rectangles_end = at::rectangles + at::room.rectangles * sizeof(rectangle_record);
        const auto collect = [&](const bodies_call& tried, khaoz_status status) {
            CAPTURE(tried.bodies_place);
            CAPTURE(tried.rectangles_place);
            test::check_storage(world, tried, status, [&](test::arena& storage, bool result) {
                if (!result)
                    return storage.put(at::input, khaoz_tiles_water_buffers{
                                                      place_in<body_record>(storage, tried.bodies_place),
                                                      place_in<rectangle_record>(storage, tried.rectangles_place),
                                                      at::room.bodies, at::room.rectangles});
                for (std::size_t i = 0; i < pool_bodies().size(); ++i)
                    storage.put(at::bodies + i * sizeof(body_record), pool_bodies()[i]);
                for (std::size_t i = 0; i < pool_rectangles().size(); ++i)
                    storage.put(at::rectangles + i * sizeof(rectangle_record), pool_rectangles()[i]);
                storage.put(at::counts, khaoz_tiles_water_counts{2, 2, 3, 3});
            });
        };
        collect({"apart"}, KHAOZ_OK);
        auto refused =
            test::refused_calls<bodies_call>({context_end - 8, input_end - 8, bodies_end - 8, rectangles_end - 8});
        for (const auto place : {context_end - 8, input_end - 8, at::bodies + 2, absent})
            refused.emplace_back().bodies_place = place;
        for (const auto place : {context_end - 8, input_end - 8, bodies_end - 8, at::rectangles + 2, absent})
            refused.emplace_back().rectangles_place = place;
        for (const auto& tried : refused)
            collect(tried, KHAOZ_ERROR_INVALID_ARGUMENT);
    }
}
