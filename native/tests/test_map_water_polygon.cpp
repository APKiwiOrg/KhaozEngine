#include "map_wide_cases.hpp"
#include "worlddata/map/water_polygon.hpp"

#include <array>
#include <bit>
#include <cmath>
#include <cstdint>
#include <fstream>
#include <iomanip>
#include <memory_resource>
#include <optional>
#include <ostream>
#include <span>
#include <sstream>
#include <string>
#include <string_view>
#include <vector>

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

namespace {

using namespace khaoz::worlddata::map;
namespace water = water_geometry;

wide_rational w(std::int64_t value) { return wide_rational::from(value); }
wide_xz xz(std::int64_t x, std::int64_t z) { return {w(x), w(z)}; }
wide_point point(std::int64_t x, std::int64_t y, std::int64_t z) { return {w(x), w(y), w(z)}; }

std::string ring(std::span<const wide_xz> polygon) {
    std::string result;
    for (const auto& vertex : polygon) {
        if (!result.empty())
            result += '|';
        result += map_wide_tests::describe(vertex.x) + "," + map_wide_tests::describe(vertex.z);
    }
    return result.empty() ? "-" : result;
}

std::string part(const std::optional<std::vector<wide_point>>& rows) {
    if (!rows)
        return "-";
    std::string result;
    for (const auto& vertex : *rows) {
        if (!result.empty())
            result += '|';
        result += map_wide_tests::describe(vertex.x) + "," + map_wide_tests::describe(vertex.y) + "," +
                  map_wide_tests::describe(vertex.z);
    }
    return result;
}

std::string ratio(exact_value value) {
    auto result = std::to_string(value.numerator());
    if (value.denominator() != 1)
        result += "/" + std::to_string(value.denominator());
    return result;
}

void draw(std::ostream& output, const khaoz::fp::FpScope& scope, const wide_xz& input) {
    const auto drawing = water_drawing_point(scope, input);
    output << "drawing\t" << ratio(drawing.x) << ',' << ratio(drawing.z) << '\t' << std::hex << std::setfill('0')
           << std::setw(8) << std::bit_cast<std::uint32_t>(drawing.x.to_single()) << ',' << std::setw(8)
           << std::bit_cast<std::uint32_t>(drawing.z.to_single()) << std::dec << '\n';
}

wide_rational one_third() {
    exact_value bounded;
    REQUIRE(exact_value::make(1, 3, bounded) == exact_status::ok);
    return wide_rational::from(bounded);
}

std::string trace() {
    const khaoz::fp::FpScope scope;
    water_exact_storage storage(*std::pmr::new_delete_resource());
    const std::array square{xz(0, 0), xz(4, 0), xz(4, 4), xz(0, 4)};
    const std::array elbow{xz(0, 0), xz(4, 0), xz(4, 2), xz(2, 2), xz(2, 4), xz(0, 4)};
    const std::array diagonal{xz(-1, 0), xz(7, 1), xz(3, 5)};
    const std::array reversed{diagonal[2], diagonal[1], diagonal[0]};
    const std::array probes{xz(0, 0), xz(4, 0), xz(0, 4), xz(4, 4), xz(2, 2), xz(3, 2), xz(2, 3), xz(3, 3), xz(1, 3)};
    const auto owned = [&](std::span<const wide_xz> polygon) {
        std::string result;
        for (const auto& probe : probes)
            result += water::ring_contains(polygon, probe) ? '1' : '0';
        return result;
    };
    const std::array straight{xz(1, 2), xz(1, 2), xz(2, 4), xz(-1, -2)};
    const water::bounds box{xz(0, 0), xz(4, 4)};
    std::ostringstream rows;
    rows << "elbow-ownership\t" << owned(elbow) << '\n';
    rows << "square-ownership\t" << owned(square) << '\n';
    rows << "edge-directions\t";
    for (const auto& point : std::array{xz(2, 0), xz(4, 2), xz(2, 4), xz(0, 2)})
        rows << water::ring_contains(square, point);
    rows << '\n';
    rows << "collinearity\t" << (water::signed_area(storage, straight).sign() == 0) << '\n';
    rows << "area\t" << map_wide_tests::describe(water::signed_area(storage, diagonal)) << '\n';
    rows << "area-reversed\t" << map_wide_tests::describe(water::signed_area(storage, reversed)) << '\n';
    rows << "clip-rational\t" << ring(water::clip_to_rect(storage, diagonal, box)) << '\n';
    rows << "clip-touch\t" << ring(water::clip_to_rect(storage, square, {xz(4, 0), xz(5, 4)})) << '\n';
    rows << "clip-edge\t" << ring(water::clip_to_rect(storage, square, box)) << '\n';
    rows << "clip-reversed\t" << ring(water::clip_to_rect(storage, reversed, box)) << '\n';

    const std::array hole{xz(1, 1), xz(1, 3), xz(3, 3), xz(3, 1)};
    const std::array touch{xz(4, 1), xz(6, 1), xz(6, 3), xz(4, 3)};
    std::array<wide_xz, 42> long_ring;
    for (std::size_t x = 0; x < 40; ++x)
        long_ring[x] = xz(static_cast<std::int64_t>(x), 1);
    long_ring[40] = xz(39, 4);
    long_ring[41] = xz(0, 4);
    rows << "area-long-ring\t" << map_wide_tests::describe(water::signed_area(storage, long_ring)) << '\n';
    rows << "clip-convex-ordered\t" << ring(water::clip_convex(storage, {diagonal, square})) << '\n';
    rows << "clip-convex-contact\t" << ring(water::clip_convex(storage, {square, touch})) << '\n';
    rows << "clip-convex-reoriented\t" << ring(water::clip_to_convex(storage, {diagonal, hole})) << '\n';
    rows << "clip-convex-positive-area\t" << ring(water::clip_to_convex(storage, {square, touch})) << '\n';
    const auto subtract = [&](std::string_view name, std::span<const wide_xz> clipper) {
        const auto polygons = water::subtract_convex(storage, {square, clipper});
        rows << name << '\t';
        for (std::size_t i = 0; i < polygons.size(); ++i) {
            if (i > 0)
                rows << ':';
            rows << ring(polygons[i]);
        }
        rows << '\n';
    };
    subtract("subtract-hole", hole);
    subtract("subtract-touch", touch);
    const auto chord = [&](std::string_view name, std::int64_t z) {
        const auto interval = water::chord_at(storage, diagonal, w(z));
        rows << name << '\t';
        if (interval)
            rows << map_wide_tests::describe(interval->minimum) << ',' << map_wide_tests::describe(interval->maximum);
        else
            rows << '-';
        rows << '\n';
    };
    chord("chord-rational", 2);
    chord("chord-vertex", 5);
    chord("chord-outside", 6);

    const std::array slope{point(0, -2, 0), point(4, 0, 0), point(4, 3, 4), point(0, 1, 4)};
    const std::array level{point(0, 0, 0), point(4, 0, 0), point(4, 0, 4), point(0, 0, 4)};
    const auto split = [&](std::string_view name, std::span<const wide_point> polygon, std::int64_t y) {
        const auto parts = water::split_at_height(storage, polygon, w(y));
        rows << name << '\t' << part(parts.above) << '/' << part(parts.at_or_below) << '\n';
    };
    split("split-crossing", slope, 0);
    split("split-touch", slope, 3);
    split("split-only-above", slope, -2);
    split("split-level", level, 0);
    split("split-empty", {}, 0);

    const auto tiny = storage.from_double(std::ldexp(1., -125));
    const auto half = storage.from_double(std::ldexp(1., -126));
    const std::array thin{xz(0, 0), wide_xz{tiny, w(0)}, wide_xz{tiny, w(2)}, xz(0, 2)};
    const auto thin_clip = water::clip_to_rect(storage, thin, {{half, w(0)}, {tiny, w(3)}});
    rows << "wide-retained\t" << ring(thin_clip) << '\n';
    draw(rows, scope, {one_third(), tiny.negate()});
    draw(rows, scope, xz(-2, 3));
    return rows.str();
}

} // namespace

TEST_SUITE("map_water_polygon") {
    TEST_CASE("water polygon boundaries and drawing coordinates match the managed trace") {
        std::ifstream fixture("fixtures/map/water-polygons.tsv");
        REQUIRE(fixture.is_open());
        std::istringstream actual(trace());
        for (std::string expected; std::getline(fixture, expected);) {
            if (expected.ends_with('\r'))
                expected.pop_back();
            CAPTURE(expected.substr(0, expected.find('\t')));
            std::string row;
            REQUIRE(static_cast<bool>(std::getline(actual, row)));
            CHECK(row == expected);
        }
        CHECK(actual.peek() == std::char_traits<char>::eof());
    }
}
