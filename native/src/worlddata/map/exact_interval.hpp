#pragma once

// Translation units calling interval functions need the strict floating-point environment in CMakeLists.txt.

#include "exact_value.hpp"

#include <algorithm>
#include <bit>
#include <cmath>
#include <limits>

namespace khaoz::worlddata::map {

struct exact_interval {
    double low;
    double high;

    static exact_interval uncertain() noexcept;
    static exact_interval integer(const fp::FpScope&, std::int64_t value) noexcept;
    static exact_interval point(const fp::FpScope&, exact_value value) noexcept;

    exact_interval add(const fp::FpScope&, exact_interval other) const noexcept;
    exact_interval multiply(const fp::FpScope&, exact_interval other) const noexcept;
    exact_interval negate() const noexcept { return {-high, -low}; }
    int strict_sign() const noexcept { return (low > 0) - (high < 0); }
};

namespace interval_detail {

inline constexpr auto infinity = std::numeric_limits<double>::infinity();
inline constexpr auto sign_bit = std::uint64_t{1} << 63U;

inline double increment(double value) noexcept {
    if (value == infinity)
        return value;
    const auto bits = std::bit_cast<std::uint64_t>(value);
    if ((bits & ~sign_bit) == 0)
        return std::bit_cast<double>(std::uint64_t{1});
    return std::bit_cast<double>((bits & sign_bit) != 0 ? bits - 1 : bits + 1);
}

inline exact_interval enclose(double low, double high) noexcept {
    if (std::isnan(low) || std::isnan(high))
        return exact_interval::uncertain();
    return {-increment(-low), increment(high)};
}
} // namespace interval_detail

inline exact_interval exact_interval::uncertain() noexcept {
    return {-interval_detail::infinity, interval_detail::infinity};
}

inline exact_interval exact_interval::integer(const fp::FpScope&, std::int64_t value) noexcept {
    const auto rounded = static_cast<double>(value);
    constexpr auto exact_limit = static_cast<std::int64_t>(std::uint64_t{1} << 53U);
    if (value >= -exact_limit && value <= exact_limit)
        return {rounded, rounded};
    if (rounded == 0x1p63)
        return {-interval_detail::increment(-rounded), rounded};
    const auto represented = static_cast<std::int64_t>(rounded);
    return {represented > value ? -interval_detail::increment(-rounded) : rounded,
            represented < value ? interval_detail::increment(rounded) : rounded};
}

inline exact_interval exact_interval::point(const fp::FpScope& scope, exact_value value) noexcept {
    const auto n = integer(scope, value.numerator()), d = integer(scope, value.denominator());
    const auto low = value.sign() < 0 ? n.low / d.low : n.low / d.high;
    const auto high = value.sign() < 0 ? n.high / d.high : n.high / d.low;
    return interval_detail::enclose(low, high);
}

inline exact_interval exact_interval::add(const fp::FpScope&, exact_interval other) const noexcept {
    return interval_detail::enclose(low + other.low, high + other.high);
}

inline exact_interval exact_interval::multiply(const fp::FpScope&, exact_interval other) const noexcept {
    const auto a = low * other.low, b = low * other.high, c = high * other.low, d = high * other.high;
    if (std::isnan(a) || std::isnan(b) || std::isnan(c) || std::isnan(d))
        return uncertain();
    return interval_detail::enclose(std::min(std::min(a, b), std::min(c, d)), std::max(std::max(a, b), std::max(c, d)));
}

} // namespace khaoz::worlddata::map
