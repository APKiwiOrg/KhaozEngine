#include "worlddata/tiles/tile_math.hpp"

#include "common/fp_scope.hpp"
#include "tiles_format_replay.hpp"
#include "tiles_inventory.hpp"
#include "tiles_manifest_frame.hpp"

#include <array>
#include <cstdint>
#include <limits>
#include <optional>
#include <ostream>
#include <span>
#include <string_view>

#include <doctest/doctest.h>

namespace khaoz::worlddata::tiles::trace {
namespace {

void region_rows(row_reader& input, manifest_frame& rows) {
    const auto x = integer(input), z = integer(input);
    const auto region = region_of(x, z);
    rows.signed_word(1, region.rx);
    rows.signed_word(2, region.rz);
    rows.signed_word(3, floor_mod(x, 64));
    rows.signed_word(4, floor_mod(z, 64));
}

void rectangle_rows(row_reader& input, manifest_frame& rows) {
    const auto from_x = integer(input), from_z = integer(input);
    const auto dx = integer(input), dz = integer(input);
    const std::int64_t margin = integer(input);
    const region_coord region{wrap_add(from_x, dx), wrap_add(from_z, dz)};
    const auto x = wrap_multiply(region.rx, 64), z = wrap_multiply(region.rz, 64);
    const auto grown = checked_rect(x - margin, z - margin, 64 + 2 * margin, 64 + 2 * margin);
    rows.signed_word(1, region.rx);
    rows.signed_word(2, region.rz);
    rows.signed_word(3, x);
    rows.signed_word(4, z);
    rows.signed_word(5, far_edge(x, 64));
    rows.signed_word(6, far_edge(z, 64));
    rows.signed_word(7, grown ? std::optional(grown->x) : std::nullopt);
    rows.signed_word(8, grown ? std::optional(grown->z) : std::nullopt);
    rows.signed_word(9, grown ? std::optional(grown->width) : std::nullopt);
    rows.signed_word(10, grown ? std::optional(grown->height) : std::nullopt);
}

void conversion_rows(const fp::FpScope& scope, row_reader& input, manifest_frame& rows) {
    const auto x = single(input), z = single(input), size = single(input);
    const auto east = tile_to_world_x(scope, x, size), south = tile_to_world_z(scope, z, size);
    rows.number(1, field_type::f32, std::optional(east));
    rows.number(2, field_type::f32, std::optional(south));
    rows.number(3, field_type::f32, std::optional(world_to_tile_x(scope, east, size)));
    rows.number(4, field_type::f32, std::optional(world_to_tile_z(scope, south, size)));
    rows.number(5, field_type::f64, std::optional(world_to_tile_x(scope, double{east}, size)));
    rows.number(6, field_type::f64, std::optional(world_to_tile_z(scope, double{south}, size)));
}

void wide_rows(const wide65& value, manifest_frame& rows) {
    rows.number(1, field_type::u64, std::optional(value.low));
    rows.number(2, field_type::u8, std::optional(value.carry));
}

wide65 distance_rows(row_reader& input, const std::optional<wide65>& last, manifest_frame& rows) {
    const std::int64_t x = integer(input), z = integer(input);
    const std::int64_t goal_x = integer(input), goal_z = integer(input);
    const auto distance = square_sum(x - goal_x, z - goal_z);
    wide_rows(distance, rows);
    std::optional<std::int32_t> order;
    if (last)
        order = distance == *last ? 0 : distance < *last ? -1 : 1;
    rows.signed_word(3, order);
    return distance;
}

void area_rows(row_reader& input, manifest_frame& rows) {
    const std::int64_t west = integer(input), south = integer(input);
    const std::int64_t east = integer(input), north = integer(input);
    wide_rows(area(static_cast<std::uint64_t>(east - west + 1), static_cast<std::uint64_t>(north - south + 1)), rows);
}

enum class placement_result : std::uint8_t { past_edge, outside, inside, inside_negative };
struct placed_tile {
    std::int32_t x, z;
};

// Region admission uses these signed comparisons inside an object loop.
#if defined(_MSC_VER)
__declspec(noinline)
#else
[[gnu::noinline]]
#endif
placement_result place_tiles(region_coord region, std::span<const std::optional<placed_tile>> tiles) {
    constexpr auto last = std::numeric_limits<std::int32_t>::max() - region_edge;
    const auto west = wrap_multiply(region.rx, region_edge), south = wrap_multiply(region.rz, region_edge);
    const auto east = wrap_add(west, region_edge), north = wrap_add(south, region_edge);
    auto result = placement_result::inside;
    for (const auto& tile : tiles) {
        if (!tile)
            return placement_result::outside;
        if (west > last || south > last)
            return placement_result::past_edge;
        if (tile->x < west || tile->x >= east || tile->z < south || tile->z >= north)
            return placement_result::outside;
        if (east <= 0 || north <= 0)
            result = placement_result::inside_negative;
    }
    return result;
}

} // namespace

void replay_coordinates(const tile_command& step, row_sink& sink) {
    constexpr std::array<std::string_view, 6> operations{"region-of",  "region-rect", "truncate",
                                                         "tile-space", "square-sum",  "area"};
    row_reader input(step.input.payload);
    const auto operation = input.word();
    REQUIRE(operation - 1 < operations.size());
    REQUIRE(inventory_member(step.entry, "operation").string() == operations.at(operation - 1));

    manifest_frame rows;
    std::optional<wide65> last;
    while (!input.remaining().empty()) {
        switch (operation) {
        case 1:
            region_rows(input, rows);
            break;
        case 2:
            rectangle_rows(input, rows);
            break;
        case 3:
            rows.signed_word(1, truncate_i32(single(input)));
            break;
        case 4:
            conversion_rows(step.scope, input, rows);
            break;
        case 5:
            last = distance_rows(input, last, rows);
            break;
        default:
            area_rows(input, rows);
        }
    }
    sink.append(step, rows.encode(step.input.step));
}

TEST_CASE("TileWorld distances and areas keep the carry past 2^64" * doctest::test_suite("tiles_coordinates")) {
    constexpr std::uint64_t side = std::uint64_t{1} << 32U;
    constexpr std::int64_t furthest = std::numeric_limits<std::uint32_t>::max();
    CHECK((area(side, side - 1) == wide65{std::uint64_t{0} - side, 0}));
    CHECK((area(side - 1, side) == wide65{std::uint64_t{0} - side, 0}));
    CHECK((area(side, side) == wide65{0, 1}));
    CHECK((square_sum(-furthest, furthest) == wide65{2 - (side << 2U), 1}));

    const auto below = square_sum(furthest, 92681), above = square_sum(92682, -furthest);
    CHECK(below.carry == 0);
    CHECK(above.carry == 1);
    CHECK(above.low < below.low);
    CHECK(below < above);
}

TEST_CASE("TileWorld floors, wraps and edges agree with 64-bit arithmetic at every signed seam" *
          doctest::test_suite("tiles_coordinates")) {
    constexpr std::int64_t least = std::numeric_limits<std::int32_t>::min(),
                           most = std::numeric_limits<std::int32_t>::max();
    constexpr auto wrap_period = std::int64_t{std::numeric_limits<std::uint32_t>::max()} + 1;
    constexpr std::array<std::int64_t, 15> seams{least, least + 1, least + 64, -65, -64,       -63,      -1,  0,
                                                 1,     63,        64,         65,  most - 64, most - 1, most};
    const auto fits = [&](std::int64_t value) { return value >= least && value <= most; };
    const auto wraps_to = [&](std::int32_t wrapped, std::int64_t exact) {
        return (exact - wrapped) % wrap_period == 0;
    };
    for (const auto a : seams) {
        CAPTURE(a);
        const auto x = static_cast<std::int32_t>(a);
        const std::int64_t west = std::int64_t{region_of(x, 0).rx} * 64;
        CHECK(west <= a);
        CHECK(a < west + 64);
        CHECK(floor_mod(x, 64) == a - west);
        for (const auto b : seams) {
            CAPTURE(b);
            const auto y = static_cast<std::int32_t>(b);
            CHECK(wraps_to(wrap_add(x, y), a + b));
            CHECK(wraps_to(wrap_multiply(x, y), a * b));
            CHECK(far_edge(x, y).has_value() == fits(a + b));
            CHECK(checked_rect(a, 0, b, 1).has_value() == fits(a + b));
            CHECK(checked_rect(0, a, 1, b).has_value() == fits(a + b));
        }
    }
    CHECK(checked_rect(-65, 64, 63, 1) == tile_rect{-65, 64, 63, 1});
    CHECK_FALSE(checked_rect(least - 1, 0, 1, 1).has_value());
    CHECK_FALSE(checked_rect(0, 0, -1, most + 1).has_value());
}

TEST_CASE("Region placement compares wrapped origins and ends as signed values" *
          doctest::test_suite("tiles_coordinates")) {
    constexpr std::array negative{std::optional{placed_tile{-64, -64}}, std::optional{placed_tile{-1, -1}}};
    constexpr std::array positive{std::optional{placed_tile{0, 0}}, std::optional{placed_tile{63, 63}}};
    CHECK(place_tiles({-1, -1}, negative) == placement_result::inside_negative);
    CHECK(place_tiles({-1, -1}, positive) == placement_result::outside);
    CHECK(place_tiles({0, 0}, positive) == placement_result::inside);
    CHECK(place_tiles({33554431, 0}, positive) == placement_result::past_edge);
}

} // namespace khaoz::worlddata::tiles::trace
