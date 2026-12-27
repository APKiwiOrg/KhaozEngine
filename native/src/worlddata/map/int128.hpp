#pragma once

#include <bit>
#include <compare>
#include <cstdint>
#include <limits>

namespace khaoz::worlddata::map {

struct uint128 {
    std::uint64_t high{};
    std::uint64_t low{};

    static constexpr uint128 from(std::uint64_t value) noexcept { return {0, value}; }

    constexpr auto operator<=>(const uint128&) const = default;
    constexpr explicit operator bool() const noexcept { return (high | low) != 0; }

    constexpr int bit_length() const noexcept {
        return high != 0 ? 128 - std::countl_zero(high) : 64 - std::countl_zero(low);
    }

    friend constexpr uint128 operator+(uint128 a, uint128 b) noexcept {
        const auto sum = a.low + b.low;
        return {a.high + b.high + (sum < a.low), sum};
    }
    friend constexpr uint128 operator-(uint128 a, uint128 b) noexcept {
        return {a.high - b.high - (a.low < b.low), a.low - b.low};
    }
    constexpr uint128 operator-() const noexcept { return uint128{} - *this; }

    friend constexpr uint128 operator<<(uint128 value, int bits) noexcept {
        if (bits == 0)
            return value;
        const auto shift = static_cast<unsigned>(bits);
        if (shift < 64U)
            return {(value.high << shift) | (value.low >> (64U - shift)), value.low << shift};
        return shift < 128U ? uint128{value.low << (shift - 64U), 0} : uint128{};
    }
    friend constexpr uint128 operator>>(uint128 value, int bits) noexcept {
        if (bits == 0)
            return value;
        const auto shift = static_cast<unsigned>(bits);
        if (shift < 64U)
            return {value.high >> shift, (value.low >> shift) | (value.high << (64U - shift))};
        return shift < 128U ? uint128::from(value.high >> (shift - 64U)) : uint128{};
    }
};

struct uint128_division {
    uint128 quotient;
    uint128 remainder;
};

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The factors are interchangeable.
constexpr uint128 portable_product(std::uint64_t a, std::uint64_t b) noexcept {
    constexpr auto mask = std::uint64_t{0xffffffff};
    const auto a0 = a & mask, a1 = a >> 32U;
    const auto b0 = b & mask, b1 = b >> 32U;
    const auto bottom = a0 * b0;
    const auto middle = a1 * b0 + (bottom >> 32U);
    const auto top = a0 * b1 + (middle & mask);
    return {a1 * b1 + (middle >> 32U) + (top >> 32U), (top << 32U) | (bottom & mask)};
}

// The divisor is positive. Start at its highest alignment that can fit in the dividend.
constexpr uint128_division portable_divide(uint128 dividend, uint128 divisor) noexcept {
    if (dividend.high == 0 && divisor.high == 0)
        return {uint128::from(dividend.low / divisor.low), uint128::from(dividend.low % divisor.low)};
    uint128 quotient{};
    const auto shift = dividend.bit_length() - divisor.bit_length();
    auto aligned = shift >= 0 ? divisor << shift : divisor;
    for (int i = shift; i >= 0; --i, aligned = aligned >> 1) {
        if (dividend >= aligned) {
            dividend = dividend - aligned;
            quotient = quotient + (uint128::from(1) << i);
        }
    }
    return {quotient, dividend};
}

inline uint128 product(std::uint64_t a, std::uint64_t b) noexcept {
#if defined(__SIZEOF_INT128__)
    __extension__ using native_uint128 = unsigned __int128;
    const auto value = static_cast<native_uint128>(a) * b;
    return {static_cast<std::uint64_t>(value >> 64U), static_cast<std::uint64_t>(value)};
#else
    return portable_product(a, b);
#endif
}

inline uint128_division divide(uint128 dividend, uint128 divisor) noexcept {
#if defined(__SIZEOF_INT128__)
    if (dividend.high == 0 && divisor.high == 0)
        return portable_divide(dividend, divisor);
    __extension__ using native_uint128 = unsigned __int128;
    const auto n = (static_cast<native_uint128>(dividend.high) << 64U) | dividend.low;
    const auto d = (static_cast<native_uint128>(divisor.high) << 64U) | divisor.low;
    const auto q = n / d;
    const auto r = n % d;
    return {{static_cast<std::uint64_t>(q >> 64U), static_cast<std::uint64_t>(q)},
            {static_cast<std::uint64_t>(r >> 64U), static_cast<std::uint64_t>(r)}};
#else
    return portable_divide(dividend, divisor);
#endif
}

inline uint128 gcd(uint128 a, uint128 b) noexcept {
    while ((a.high | b.high) != 0) {
        if (!b)
            return a;
        const auto remainder = divide(a, b).remainder;
        a = b;
        b = remainder;
    }
    while (b.low != 0) {
        const auto remainder = a.low % b.low;
        a.low = b.low;
        b.low = remainder;
    }
    return a;
}

constexpr std::uint64_t magnitude(std::int64_t value) noexcept {
    const auto bits = static_cast<std::uint64_t>(value);
    return value < 0 ? std::uint64_t{0} - bits : bits;
}

struct int128 {
    uint128 bits;

    constexpr explicit int128(uint128 value) : bits(value) {}
    constexpr explicit int128(std::int64_t value = 0)
        : bits(value < 0 ? UINT64_MAX : 0, static_cast<std::uint64_t>(value)) {}

    constexpr bool negative() const noexcept { return (bits.high >> 63U) != 0; }
    constexpr uint128 absolute() const noexcept { return negative() ? -bits : bits; }
    constexpr int128 operator-() const noexcept { return int128{-bits}; }
    constexpr auto operator<=>(const int128& other) const noexcept {
        if (negative() != other.negative())
            return negative() ? std::strong_ordering::less : std::strong_ordering::greater;
        return bits <=> other.bits;
    }
    constexpr bool operator==(const int128&) const noexcept = default;

    friend constexpr int128 operator+(int128 a, int128 b) noexcept { return int128{a.bits + b.bits}; }
    friend constexpr int128 operator-(int128 a, int128 b) noexcept { return int128{a.bits - b.bits}; }
};

inline int128 signed_product(std::int64_t a, std::int64_t b) noexcept {
    const auto value = product(magnitude(a), magnitude(b));
    return int128{(a < 0) != (b < 0) ? -value : value};
}

constexpr bool fits_int64(int128 value) noexcept {
    return value >= int128{std::numeric_limits<std::int64_t>::min()} &&
           value <= int128{std::numeric_limits<std::int64_t>::max()};
}

/// The value of one that fits_int64.
constexpr std::int64_t low_int64(int128 value) noexcept { return std::bit_cast<std::int64_t>(value.bits.low); }

} // namespace khaoz::worlddata::map
