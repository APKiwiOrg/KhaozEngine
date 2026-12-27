#include "exact_affine.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <cmath>
#include <limits>

namespace khaoz::worlddata::map {

namespace {
constexpr auto infinity = std::numeric_limits<double>::infinity();
constexpr auto sign_bit = std::uint64_t{1} << 63U;

double increment(double value) noexcept {
    if (value == infinity)
        return value;
    const auto bits = std::bit_cast<std::uint64_t>(value);
    if ((bits & ~sign_bit) == 0)
        return std::bit_cast<double>(std::uint64_t{1});
    return std::bit_cast<double>((bits & sign_bit) != 0 ? bits - 1 : bits + 1);
}

exact_interval enclose(double low, double high) noexcept {
    if (std::isnan(low) || std::isnan(high))
        return exact_interval::uncertain();
    return {-increment(-low), increment(high)};
}
} // namespace

exact_interval exact_interval::uncertain() noexcept { return {-infinity, infinity}; }

exact_interval exact_interval::integer(const fp::FpScope&, std::int64_t value) noexcept {
    const auto rounded = static_cast<double>(value);
    constexpr auto exact_limit = static_cast<std::int64_t>(std::uint64_t{1} << 53U);
    if (value >= -exact_limit && value <= exact_limit)
        return {rounded, rounded};
    if (rounded == 0x1p63)
        return {-increment(-rounded), rounded};
    const auto represented = static_cast<std::int64_t>(rounded);
    return {represented > value ? -increment(-rounded) : rounded, represented < value ? increment(rounded) : rounded};
}

exact_interval exact_interval::point(const fp::FpScope& scope, exact_value value) noexcept {
    const auto n = integer(scope, value.numerator()), d = integer(scope, value.denominator());
    const auto low = value.sign() < 0 ? n.low / d.low : n.low / d.high;
    const auto high = value.sign() < 0 ? n.high / d.high : n.high / d.low;
    return enclose(low, high);
}

exact_interval exact_interval::add(const fp::FpScope&, exact_interval other) const noexcept {
    return enclose(low + other.low, high + other.high);
}

exact_interval exact_interval::multiply(const fp::FpScope&, exact_interval other) const noexcept {
    const auto a = low * other.low, b = low * other.high, c = high * other.low, d = high * other.high;
    if (std::isnan(a) || std::isnan(b) || std::isnan(c) || std::isnan(d))
        return uncertain();
    return enclose(std::min({a, b, c, d}), std::max({a, b, c, d}));
}

wide_integer exact_affine::coefficient_token::load(std::span<const std::byte> storage) const noexcept {
    return length == 0 ? wide_integer{inline_value} : wide_integer::load(storage.subspan(offset, length), sign);
}

exact_interval exact_affine::coefficient_token::interval(const fp::FpScope& scope,
                                                         std::span<const std::byte> storage) const noexcept {
    if (length == 0)
        return exact_interval::integer(scope, inline_value);
    const auto bytes = storage.subspan(offset, length);
    const auto skipped = bytes.size() > 8 ? bytes.size() - 8 : 0;
    std::uint64_t leading = 0;
    for (auto i = bytes.size(); i > skipped; --i)
        leading = (leading << 8U) | std::to_integer<std::uint64_t>(bytes[i - 1]);
    const auto d = std::scalbn(static_cast<double>(leading), static_cast<int>(8 * skipped));
    if (!std::isfinite(d))
        return exact_interval::uncertain();
    const auto positive = enclose(d, d);
    return sign < 0 ? positive.negate() : positive;
}

} // namespace khaoz::worlddata::map
