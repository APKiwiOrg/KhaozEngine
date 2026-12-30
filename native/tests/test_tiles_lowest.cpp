#include "worlddata/tiles/lowest_corner.hpp"

#include "common/fp_scope.hpp"
#include "fp_test_environment.hpp"
#include "tiles_format_replay.hpp"
#include "tiles_inventory.hpp"
#include "tiles_manifest_frame.hpp"
#include "tiles_outcome_rows.hpp"
#include "tiles_product_fixture.hpp"
#include "tiles_world_replay.hpp"
#include "worlddata/tiles/ground_lattice.hpp"
#include "worldstore_checks.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <optional>
#include <ostream>
#include <string_view>
#include <utility>
#include <vector>

#include <doctest/doctest.h>

namespace khaoz::worlddata::tiles::trace {
namespace {

double wide(row_reader& input) {
    const std::uint64_t low = input.word();
    return std::bit_cast<double>(low | (std::uint64_t{input.word()} << 32U));
}

corner_range read_range(row_reader& input, std::int32_t plane) {
    const auto x0 = integer(input), x1 = integer(input), z0 = integer(input);
    return {plane, x0, x1, z0, integer(input)};
}

plan_extents read_extents(row_reader& input) {
    const auto min_x = wide(input), max_x = wide(input), min_z = wide(input);
    return {min_x, max_x, min_z, wide(input)};
}

void lowest_rows(const fp::FpScope& scope, const version& world, row_reader& input, manifest_frame& rows) {
    const bool under = input.word() == 1;
    const auto plane = integer(input);
    const auto range =
        under ? loaded_corners(product_view_of(world, product_need::world)).under(scope, read_extents(input), plane)
              : read_range(input, plane);
    product_outcome outcome;
    const auto found = lowest_corner(scope, world, range, outcome);
    if (add_failure(rows, outcome))
        return;
    const auto edge = [&](std::uint32_t id, std::int32_t corner) {
        rows.signed_word(id, under ? std::optional(corner) : std::nullopt);
    };
    edge(1, range.x0);
    edge(2, range.x1);
    edge(3, range.z0);
    edge(4, range.z1);
    rows.number(5, field_type::i16, std::optional(found.height_cm));
    rows.number(6, field_type::i64, std::optional(found.corners_read));
}

} // namespace

void replay_lowest(const tile_command& step, row_sink& sink) {
    row_reader input(step.input.payload);
    REQUIRE(input.word() == 1);
    REQUIRE(inventory_member(step.entry, "operation").string() == "lowest-corner");
    replay_worlds(step, input, {ground_world_bytes, read_ground_world, lowest_rows}, sink);
}

} // namespace khaoz::worlddata::tiles::trace

namespace {
using namespace khaoz::worlddata::tiles;
namespace test = khaoz::test;
using test::all_zero;

constexpr std::int32_t least = std::numeric_limits<std::int32_t>::min();
constexpr std::int32_t greatest = std::numeric_limits<std::int32_t>::max();
constexpr std::int32_t first_region = least / region_edge, last_region = greatest / region_edge;
/// Keys whose origin wraps onto the first region of the domain and onto region zero.
constexpr std::int32_t past_the_last = last_region + 1, whole_turn = 67108864;
/// The corners a region owns, and those with the seams it supplies when no neighbour is resident.
constexpr std::int64_t owned = 4096, supplied = 4225;
constexpr std::size_t tiles_per_region = 4096;

test::region_draft level(region_coord coord, std::int16_t height_cm) {
    auto body = test::empty_region(coord);
    body.planes.front().heights.emplace(tiles_per_region, height_cm);
    return body;
}

/// The same with a second plane that the first one lifts.
test::region_draft lifted(region_coord coord, std::int16_t height_cm) {
    auto body = level(coord, height_cm);
    body.planes.emplace_back();
    return body;
}

constexpr corner_range everywhere(std::int32_t plane = 0) { return {plane, least, greatest, least, greatest}; }

struct answer {
    corner_minimum found;
    product_outcome outcome;
};

answer ask(const test::product_publication& world, const corner_range& range) {
    const khaoz::fp::FpScope scope;
    answer result{};
    result.found = lowest_corner(scope, *world.snapshot, range, result.outcome);
    return result;
}

void check_lowest(const test::product_publication& world, const corner_range& range, const corner_minimum& wanted) {
    CAPTURE(range.plane);
    CAPTURE(range.x0);
    CAPTURE(range.x1);
    CAPTURE(range.z0);
    CAPTURE(range.z1);
    const auto [found, outcome] = ask(world, range);
    CHECK_FALSE(outcome.failed());
    CHECK(found.height_cm == wanted.height_cm);
    CHECK(found.corners_read == wanted.corners_read);
}

/// The definition: every corner of the range through its own read, counted when a region supplies it.
corner_minimum one_by_one(const test::product_publication& world, const corner_range& range) {
    const khaoz::fp::FpScope scope;
    const auto view = product_view_of(*world.snapshot, product_need::world);
    corner_minimum lowest{std::numeric_limits<std::int16_t>::max(), 0};
    product_outcome outcome;
    for (std::int64_t z = range.z0; z <= range.z1; ++z)
        for (std::int64_t x = range.x0; x <= range.x1; ++x) {
            const tile_coord corner{static_cast<std::int32_t>(x), static_cast<std::int32_t>(z), range.plane};
            const auto sample = legacy_corner(scope, view, corner, outcome);
            lowest.height_cm = std::min(lowest.height_cm, sample.height_cm);
            lowest.corners_read += sample.has_owner ? 1 : 0;
        }
    REQUIRE_FALSE(outcome.failed());
    return lowest;
}

/// Heights above the base that differ from corner to corner.
test::region_draft uneven(region_coord coord, std::int32_t seed) {
    std::vector<std::int16_t> heights(tiles_per_region);
    for (std::size_t i = 0; i < heights.size(); ++i)
        heights[i] = static_cast<std::int16_t>((static_cast<std::int32_t>(i) * 37 + seed * 211) % 991 + 50);
    auto body = test::empty_region(coord);
    body.planes.front().heights.emplace(heights);
    return body;
}

struct corner_run {
    std::int32_t first, last;
};

struct seam_site {
    region_coord southwest;
    /// Runs of corners near the seams that the four regions share.
    std::vector<corner_run> runs;
};

using record_places = std::array<std::size_t, 4>;

/// Where each argument of one call lies in an arena, with the records in the order lowest, read, outcome, refusal.
struct corner_call {
    static constexpr std::size_t context = 0, range = 64, lowest = 192, read = 200, outcome = 256, refusal = 320,
                                 bytes = 448, absent = std::numeric_limits<std::size_t>::max();
    static constexpr record_places apart{lowest, read, outcome, refusal};
    static constexpr std::array<std::size_t, 4> sizes{sizeof(std::int16_t), sizeof(std::int64_t),
                                                      sizeof(khaoz_tiles_product_outcome), sizeof(khaoz_tiles_refusal)};

    std::string_view name;
    record_places records = apart;
    std::array<bool, 4> clears{true, true, true, true};
    std::size_t context_place = context, range_place = range;

    template <class T> static T* place(test::arena& storage, std::size_t offset) {
        return offset == absent ? nullptr : storage.at<T>(offset);
    }

    [[nodiscard]] khaoz_status run(khaoz_worldstore_token lease, test::arena& storage) const {
        return khaoz_tiles_lowest_corner(
            lease, place<khaoz_tiles_read_context>(storage, context_place),
            place<khaoz_tiles_corner_range>(storage, range_place), place<std::int16_t>(storage, records[0]),
            place<std::int64_t>(storage, records[1]), place<khaoz_tiles_product_outcome>(storage, records[2]),
            place<khaoz_tiles_refusal>(storage, records[3]));
    }
};

khaoz_tiles_corner_range request_of(const corner_range& range) {
    return {static_cast<std::uint32_t>(sizeof(khaoz_tiles_corner_range)),
            khaoz_native_abi_version(),
            range.plane,
            range.x0,
            range.x1,
            range.z0,
            range.z1};
}

} // namespace

TEST_SUITE("tiles_lowest") {
    TEST_CASE("FullDomainIncludesTheUnsuppliedBase") {
        auto input = test::empty_world(2);
        input.residents = {lifted({0, 0}, 500)};
        test::product_document document;
        const auto world = document.publish(input);
        // The domain has 2^64 corners, none at all to a 64-bit area.
        check_lowest(world, everywhere(), {0, supplied});
        check_lowest(world, everywhere(1), {300, supplied});
        check_lowest(world, {1, 0, 64, 0, 64}, {800, supplied});
        check_lowest(world, {1, 0, 63, 0, 63}, {800, owned});
        check_lowest(world, {1, 0, 65, 0, 64}, {300, supplied});
        check_lowest(world, {1, 1000, greatest, least, -1000}, {300, 0});
        for (const auto& empty : {corner_range{1, greatest, least, greatest, least}, corner_range{1, 9, 2, 0, 9},
                                  corner_range{1, 0, 9, 9, 2}, corner_range{1, 5, 4, 5, 4}})
            check_lowest(world, empty, {std::numeric_limits<std::int16_t>::max(), 0});
    }

    TEST_CASE("EveryRangeOverTheSeamsMatchesItsCornersReadOneByOne") {
        const std::vector<seam_site> sites{
            {{0, 0}, {{62, 62}, {62, 63}, {62, 64}, {62, 66}, {63, 65}, {64, 64}, {64, 65}, {65, 66}}},
            {{last_region, last_region},
             {{greatest - 1, greatest},
              {greatest, greatest},
              {least, least},
              {least, least + 1},
              {least + 1, least + 2}}}};
        constexpr std::uint32_t subsets = 16;
        test::product_document document;
        for (const auto& [southwest, runs] : sites)
            for (std::uint32_t mask = 0; mask < subsets; ++mask)
                for (const bool reversed : {false, true}) {
                    CAPTURE(southwest.rx);
                    CAPTURE(mask);
                    CAPTURE(reversed);
                    auto input = test::empty_world();
                    for (std::int32_t slot = 0; slot < 4; ++slot) {
                        // The region past the last one of the domain is the first one.
                        const auto next = [](std::int32_t region) {
                            return region == last_region ? first_region : region + 1;
                        };
                        const region_coord coord{slot % 2 == 0 ? southwest.rx : next(southwest.rx),
                                                 slot < 2 ? southwest.rz : next(southwest.rz)};
                        if (((mask >> static_cast<std::uint32_t>(slot)) & 1U) != 0)
                            input.residents.push_back(uneven(coord, slot + 1));
                    }
                    if (reversed)
                        std::ranges::reverse(input.residents);
                    const auto world = document.publish(input);
                    for (const auto& x : runs)
                        for (const auto& z : runs) {
                            const corner_range range{0, x.first, x.last, z.first, z.last};
                            check_lowest(world, range, one_by_one(world, range));
                        }
                }
    }

    TEST_CASE("FirstReadInDocumentOrderNamesTheFailure") {
        // Heights on plane 1 that end before local corner 63 0, which a missing region to the east takes over the seam.
        const auto cut = [](region_coord coord) {
            auto body = lifted(coord, 500);
            body.planes.back().heights.emplace(63, std::int16_t{350});
            return body;
        };
        const auto past_the_end = [](region_coord coord) {
            return product_outcome{KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE,
                                   KHAOZ_TILES_PARAMETER_NONE,
                                   KHAOZ_TILES_OUTCOME_FIELD_HEIGHTS,
                                   coord,
                                   1,
                                   63};
        };
        const auto no_plane = [](region_coord coord) {
            return product_outcome{KHAOZ_TILES_OUTCOME_ARGUMENT_OUT_OF_RANGE,
                                   KHAOZ_TILES_PARAMETER_P,
                                   KHAOZ_TILES_OUTCOME_FIELD_NONE,
                                   coord,
                                   1,
                                   std::nullopt};
        };
        const product_outcome bad_plane{KHAOZ_TILES_OUTCOME_ARGUMENT_OUT_OF_RANGE,
                                        KHAOZ_TILES_PARAMETER_PLANE,
                                        KHAOZ_TILES_OUTCOME_FIELD_NONE,
                                        std::nullopt,
                                        2,
                                        std::nullopt};
        test::product_document document;
        const auto fails = [&](const test::product_publication& world, const corner_range& range,
                               const product_outcome& wanted) {
            const auto [found, outcome] = ask(world, range);
            CHECK((outcome == wanted));
            CHECK((found == corner_minimum{}));
        };
        const auto listed = [&](std::vector<test::region_draft> residents) {
            auto input = test::empty_world(2);
            input.residents = std::move(residents);
            return document.publish_drafted(input);
        };
        const region_coord west{0, 1}, flat{5, 5};
        const auto south = lifted({1, 0}, 400), southwest = lifted({0, 0}, 300);

        fails(listed({cut(west)}), everywhere(1), past_the_end(west));
        // The seam north of region 1 0 meets the short heights before their own region has its turn.
        const auto south_first = listed({south, level(flat, 600), cut(west)});
        fails(south_first, everywhere(1), past_the_end(west));
        fails(listed({level(flat, 600), south, cut(west)}), everywhere(1), no_plane(flat));
        // A region whose origin wraps onto the short one has no turn at all.
        fails(listed({lifted({whole_turn, 1}, 100), level(flat, 600), cut(west)}), everywhere(1), no_plane(flat));
        // A seam that a resident region owns is left to that region.
        const region_coord later{5, 0};
        fails(listed({southwest, level(later, 600), cut({1, 0})}), {1, least, greatest, 1, 63}, no_plane(later));
        // The northern seam comes before the northeast corner.
        fails(listed({southwest, level({1, 0}, 400), cut({-1, 1})}), everywhere(1), past_the_end({-1, 1}));

        check_lowest(south_first, {1, 0, 62, 64, 64}, {350, 63});
        check_lowest(south_first, everywhere(), {0, 3 * supplied - 1});
        fails(south_first, {2, 0, 0, 64, 64}, bad_plane);
        fails(south_first, {2, -9, -9, -9, -9}, bad_plane);
        check_lowest(south_first, {2, 1, 0, 0, 0}, {std::numeric_limits<std::int16_t>::max(), 0});
    }

    TEST_CASE("ExtentsBecomeCornersInsideTheLoadedRegions") {
        constexpr float tile_size = 1.3F;
        constexpr double seam = 64.0 * double{tile_size}, infinite = std::numeric_limits<double>::infinity(),
                         nan = std::numeric_limits<double>::quiet_NaN(), huge = 1e30;
        // A float quotient would put this back on the corner.
        const double past = std::nextafter(seam, infinite);
        const khaoz::fp::FpScope scope;
        test::product_document document;
        const auto bounds_of = [&](std::vector<test::region_draft> residents) {
            auto input = test::empty_world();
            input.header.tile_size = tile_size;
            input.residents = std::move(residents);
            return loaded_corners(product_view_of(*document.publish(input).snapshot, product_need::world));
        };
        const auto under = [&](const loaded_corners& loaded, const plan_extents& metres, const corner_range& wanted) {
            const auto range = loaded.under(scope, metres, wanted.plane);
            CAPTURE(metres.min_x);
            CAPTURE(range.x0);
            CAPTURE(range.x1);
            CAPTURE(range.z0);
            CAPTURE(range.z1);
            CHECK((range == wanted));
        };

        const auto islands = bounds_of({level({1, 2}, 0), level({-1, 0}, 0)});
        under(islands, {-10.0, 20.0, -50.0, -3.0}, {7, -8, 16, 2, 39});
        under(islands, {seam, seam, -seam, -seam}, {0, 64, 64, 64, 64});
        under(islands, {past, past, -past, -past}, {0, 64, 65, 64, 65});
        under(islands, {-huge, huge, -huge, huge}, {0, -64, 128, 0, 192});
        under(islands, {-infinite, infinite, -infinite, infinite}, {0, -64, 128, 0, 192});
        under(islands, {huge, infinite, -infinite, -huge}, {0, 128, 128, 192, 192});
        under(islands, {nan, nan, nan, nan}, {0, -64, -64, 0, 0});
        under(islands, {20.0, -10.0, -3.0, -50.0}, {0, 15, -7, 38, 3});

        const auto none = bounds_of({});
        under(none, {-huge, huge, -huge, huge}, {0, 0, 0, 0, 0});
        const auto ends = bounds_of({level({last_region, first_region}, 0), level({first_region, last_region}, 0)});
        under(ends, {-huge, huge, -huge, huge}, everywhere());
        const auto wrapped = bounds_of({level({0, 0}, 0), level({whole_turn, past_the_last}, 0)});
        under(wrapped, {-huge, huge, -huge, huge}, {0, 0, greatest, 0, greatest});
    }

    TEST_CASE("LowestExportKeepsAnswerFailureRefusalAndTransportApart") {
        auto input = test::empty_world(2);
        // Rounded up, the plane height would be a centimetre more.
        input.header.plane_height = 3.004F;
        input.residents = {lifted({0, 0}, 500)};
        input.residents.front().planes.front().heights.emplace(tiles_per_region - 1, std::int16_t{500});
        test::product_document document;
        auto world = document.publish_drafted(input);
        auto context = world.context;
        const auto lease = world.lease.token;
        std::int16_t lowest{};
        std::int64_t read{};
        khaoz_tiles_product_outcome outcome{};
        khaoz_tiles_refusal refusal{};
        const auto call = [&](const corner_range& range) {
            test::dirty(lowest, read, outcome, refusal);
            const auto request = request_of(range);
            return test::with_hostile_fp([&] {
                return khaoz_tiles_lowest_corner(lease, &context, &request, &lowest, &read, &outcome, &refusal);
            });
        };
        const auto answers = [&](const corner_range& range, const corner_minimum& wanted) {
            CHECK(call(range) == KHAOZ_OK);
            CHECK(lowest == wanted.height_cm);
            CHECK(read == wanted.corners_read);
            CHECK((all_zero(outcome) && all_zero(refusal)));
        };
        const auto is_clear = [&] { return lowest == 0 && read == 0; };

        answers({1, 0, 64, 0, 62}, {800, 4095});
        answers({1, 0, 65, 0, 62}, {300, 4095});
        answers({5, 1, 0, 0, 0}, {std::numeric_limits<std::int16_t>::max(), 0});

        CHECK(call({2, 0, 0, 0, 0}) == KHAOZ_OK);
        CHECK((outcome.kind == KHAOZ_TILES_OUTCOME_ARGUMENT_OUT_OF_RANGE &&
               outcome.parameter == KHAOZ_TILES_PARAMETER_PLANE && outcome.plane == 2));
        CHECK((is_clear() && all_zero(refusal)));
        CHECK(call(everywhere()) == KHAOZ_OK);
        CHECK((outcome.kind == KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE &&
               outcome.field == KHAOZ_TILES_OUTCOME_FIELD_HEIGHTS && outcome.index == 4095));
        CHECK((is_clear() && all_zero(refusal)));

        ++context.expected_lineage;
        CHECK(call({1, 1, 0, 0, 0}) == KHAOZ_OK);
        CHECK(refusal.reason == KHAOZ_TILES_WRONG_LINEAGE);
        CHECK((is_clear() && all_zero(outcome)));
        --context.expected_lineage;
        REQUIRE(world.lease.release() == KHAOZ_OK);
        CHECK(call({0, 0, 0, 0, 0}) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK((is_clear() && all_zero(outcome) && all_zero(refusal)));
    }

    TEST_CASE("LowestExportLeavesSharedStorageAloneAndClearsTheRest") {
        using at = corner_call;
        constexpr std::array inputs{std::pair{at::context, sizeof(khaoz_tiles_read_context)},
                                    std::pair{at::range, sizeof(khaoz_tiles_corner_range)}};
        auto input = test::empty_world();
        input.residents = {level({0, 0}, 125)};
        test::product_document document;
        const auto world = document.publish(input);
        auto context = world.context;
        auto request = request_of({0, 0, 2, 0, 3});
        const auto check = [&](const corner_call& tried, khaoz_status status) {
            CAPTURE(tried.name);
            CAPTURE(tried.records[0]);
            CAPTURE(tried.records[1]);
            CAPTURE(tried.records[2]);
            CAPTURE(tried.records[3]);
            test::arena storage(at::bytes);
            storage.put(at::context, context);
            storage.put(at::range, request);
            auto wanted = storage;
            for (std::size_t i = 0; i < tried.records.size(); ++i)
                if (tried.clears.at(i))
                    wanted.clear(tried.records.at(i), at::sizes.at(i));
            if (status == KHAOZ_OK) {
                wanted.put(at::lowest, std::int16_t{125});
                wanted.put(at::read, std::int64_t{12});
            }
            CHECK(tried.run(world.lease.token, storage) == status);
            CHECK((storage.bytes() == wanted.bytes()));
        };
        const auto refuse = [&](std::string_view name, std::size_t record, std::size_t place, auto... untouched) {
            corner_call tried{name};
            tried.records.at(record) = place;
            tried.clears.at(record) = false;
            ((tried.clears.at(untouched) = false), ...);
            check(tried, KHAOZ_ERROR_INVALID_ARGUMENT);
        };
        check({"apart"}, KHAOZ_OK);
        for (std::size_t record = 0; record < at::apart.size(); ++record) {
            for (const auto& [start, bytes] : inputs)
                refuse("in an input", record, (start + bytes - 8) / 8 * 8);
            refuse("misaligned", record, at::apart.at(record) + 1);
            refuse("absent", record, at::absent);
            for (std::size_t other = record + 1; other < at::apart.size(); ++other)
                refuse("in another record", record, at::apart.at(other), other);
        }
        check({"no context", at::apart, {true, true, true, true}, at::absent}, KHAOZ_ERROR_INVALID_ARGUMENT);
        check({"no range", at::apart, {true, true, true, true}, at::context, at::absent}, KHAOZ_ERROR_INVALID_ARGUMENT);
        --request.byte_size;
        check({"short range"}, KHAOZ_ERROR_INVALID_ARGUMENT);
        ++request.byte_size;
        ++request.abi_version;
        check({"other ABI version"}, KHAOZ_ERROR_UNSUPPORTED);
        --request.abi_version;
        --context.byte_size;
        check({"short context"}, KHAOZ_ERROR_INVALID_ARGUMENT);
    }
}
