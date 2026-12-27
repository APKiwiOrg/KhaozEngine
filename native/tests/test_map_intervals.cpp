#include "common/fp_scope.hpp"
#include "worlddata/map/exact_affine.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <bit>
#include <cmath>
#include <cstdint>
#include <limits>

namespace {

constexpr std::int64_t power_of_two(int exponent) {
    return static_cast<std::int64_t>(std::uint64_t{1} << static_cast<unsigned>(exponent));
}

using khaoz::worlddata::map::exact_interval;
using khaoz::worlddata::map::exact_status;
using khaoz::worlddata::map::exact_value;

constexpr auto infinity = std::numeric_limits<double>::infinity();
constexpr auto sign_bit = std::uint64_t{1} << 63U;

std::uint64_t bits(double value) noexcept { return std::bit_cast<std::uint64_t>(value); }

double reference_increment(double value) noexcept {
    if (value == infinity)
        return value;
    const auto encoded = bits(value);
    if ((encoded & ~sign_bit) == 0)
        return std::bit_cast<double>(std::uint64_t{1});
    return std::bit_cast<double>((encoded & sign_bit) != 0 ? encoded - 1 : encoded + 1);
}

exact_interval reference_enclose(double low, double high) noexcept {
    if (std::isnan(low) || std::isnan(high))
        return {-infinity, infinity};
    return {-reference_increment(-low), reference_increment(high)};
}

exact_interval reference_multiply(exact_interval left, exact_interval right) noexcept {
    const auto a = left.low * right.low, b = left.low * right.high;
    const auto c = left.high * right.low, d = left.high * right.high;
    if (std::isnan(a) || std::isnan(b) || std::isnan(c) || std::isnan(d))
        return {-infinity, infinity};
    return reference_enclose(std::min({a, b, c, d}), std::max({a, b, c, d}));
}

exact_interval reference_integer(std::int64_t value) noexcept {
    const auto rounded = static_cast<double>(value);
    constexpr auto exact_limit = power_of_two(53);
    if (value >= -exact_limit && value <= exact_limit)
        return {rounded, rounded};
    if (rounded == 0x1p63)
        return {-reference_increment(-rounded), rounded};
    const auto represented = static_cast<std::int64_t>(rounded);
    return {represented > value ? -reference_increment(-rounded) : rounded,
            represented < value ? reference_increment(rounded) : rounded};
}

exact_interval reference_point(exact_value value) noexcept {
    const auto n = reference_integer(value.numerator()), d = reference_integer(value.denominator());
    const auto low = value.sign() < 0 ? n.low / d.low : n.low / d.high;
    const auto high = value.sign() < 0 ? n.high / d.high : n.high / d.low;
    return reference_enclose(low, high);
}

} // namespace

TEST_CASE("interval endpoints retain their bits at floating-point boundaries" * doctest::test_suite("map_numbers")) {
    const khaoz::fp::FpScope scope;
    constexpr auto subnormal = std::numeric_limits<double>::denorm_min();
    constexpr auto largest = std::numeric_limits<double>::max();
    constexpr auto quiet_nan = std::bit_cast<double>(std::uint64_t{0x7ff8'0000'0000'002a});
    constexpr auto signalling_nan = std::bit_cast<double>(std::uint64_t{0x7ff0'0000'0000'002a});
    constexpr std::array intervals{
        exact_interval{-0.0, -0.0},
        exact_interval{0.0, 0.0},
        exact_interval{-0.0, 0.0},
        exact_interval{-infinity, infinity},
        exact_interval{-infinity, -infinity},
        exact_interval{infinity, infinity},
        exact_interval{-subnormal, subnormal},
        exact_interval{subnormal, subnormal},
        exact_interval{-subnormal, -subnormal},
        exact_interval{-largest, largest},
        exact_interval{quiet_nan, quiet_nan},
        exact_interval{signalling_nan, signalling_nan},
        exact_interval{-2.0, 4.0},
        exact_interval{1.0, 2.0},
        exact_interval{-4.0, -1.0},
    };
    for (std::size_t i = 0; i < intervals.size(); ++i) {
        for (std::size_t j = 0; j < intervals.size(); ++j) {
            CAPTURE(i);
            CAPTURE(j);
            const auto left = intervals[i], right = intervals[j];
            const auto expected_sum = reference_enclose(left.low + right.low, left.high + right.high);
            const auto expected_product = reference_multiply(left, right);
            const auto sum = left.add(scope, right), product = left.multiply(scope, right);
            CHECK(bits(sum.low) == bits(expected_sum.low));
            CHECK(bits(sum.high) == bits(expected_sum.high));
            CHECK(bits(product.low) == bits(expected_product.low));
            CHECK(bits(product.high) == bits(expected_product.high));
        }
    }

    constexpr auto first_inexact = (power_of_two(53)) + 1;
    constexpr std::array numerators{std::int64_t{0}, first_inexact, -first_inexact,
                                    std::numeric_limits<std::int64_t>::min(), std::numeric_limits<std::int64_t>::max()};
    for (const auto numerator : numerators) {
        CAPTURE(numerator);
        const auto integer = exact_interval::integer(scope, numerator);
        const auto expected_integer = reference_integer(numerator);
        CHECK(bits(integer.low) == bits(expected_integer.low));
        CHECK(bits(integer.high) == bits(expected_integer.high));
        for (const auto denominator : {std::int64_t{3}, first_inexact}) {
            CAPTURE(denominator);
            exact_value value;
            REQUIRE(exact_value::make(numerator, denominator, value) == exact_status::ok);
            const auto point = exact_interval::point(scope, value), expected_point = reference_point(value);
            CHECK(bits(point.low) == bits(expected_point.low));
            CHECK(bits(point.high) == bits(expected_point.high));
        }
    }
}
