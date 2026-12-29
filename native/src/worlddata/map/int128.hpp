#pragma once

#include <bit>
#include <compare>
#include <cstdint>
#include <limits>

#if defined(_MSC_VER) && !defined(__clang__) && (defined(_M_X64) || defined(_M_ARM64))
#include <intrin.h>
#endif
#if defined(_MSC_VER) && !defined(__clang__) && defined(_M_X64)
#include <immintrin.h>
#endif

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

inline uint128 product(std::uint64_t a, std::uint64_t b) noexcept {
#if defined(_MSC_VER) && !defined(__clang__) && defined(_M_X64)
    std::uint64_t high;
    const auto low = _umul128(a, b, &high);
    return {high, low};
#elif defined(_MSC_VER) && !defined(__clang__) && defined(_M_ARM64)
    return {__umulh(a, b), a * b};
#elif defined(__SIZEOF_INT128__)
    __extension__ using native_uint128 = unsigned __int128;
    const auto value = static_cast<native_uint128>(a) * b;
    return {static_cast<std::uint64_t>(value >> 64U), static_cast<std::uint64_t>(value)};
#else
    return portable_product(a, b);
#endif
}

namespace int128_detail {

inline constexpr auto half_word_base = std::uint64_t{1} << 32U;
inline constexpr auto half_word_mask = half_word_base - 1;

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
constexpr std::uint64_t divide_digit(std::uint64_t prefix, std::uint64_t digit, std::uint64_t divisor) noexcept {
    const auto divisor_high = divisor >> 32U;
    const auto divisor_low = divisor & half_word_mask;
    auto quotient = prefix / divisor_high;
    auto remainder = prefix % divisor_high;
    while (quotient >= half_word_base || quotient * divisor_low > (remainder << 32U) + digit) {
        --quotient;
        remainder += divisor_high;
        if (remainder >= half_word_base)
            break;
    }
    return quotient;
}

/// Divides a two-word dividend by one word after its quotient is known to fit one word.
constexpr std::uint64_t divide_word_portable(uint128 dividend, std::uint64_t divisor,
                                             std::uint64_t& remainder) noexcept {
    const auto shift = std::countl_zero(divisor);
    const auto normalized = dividend << shift;
    const auto d = divisor << static_cast<unsigned>(shift);
    const auto high_digit = normalized.low >> 32U;
    const auto low_digit = normalized.low & half_word_mask;
    const auto high_quotient = divide_digit(normalized.high, high_digit, d);
    const auto middle = (normalized.high << 32U) + high_digit - high_quotient * d;
    const auto low_quotient = divide_digit(middle, low_digit, d);
    remainder = ((middle << 32U) + low_digit - low_quotient * d) >> static_cast<unsigned>(shift);
    return (high_quotient << 32U) | low_quotient;
}

#if defined(_MSC_VER) && !defined(__clang__) && defined(_M_X64)
inline std::uint64_t divide_word_intrinsic(uint128 dividend, std::uint64_t divisor, std::uint64_t& remainder) noexcept {
    return _udiv128(dividend.high, dividend.low, divisor, &remainder);
}
#endif

template <auto divide_word> inline uint128_division divide_normalized(uint128 dividend, uint128 divisor) noexcept {
    if (divisor.high == 0) {
        const auto high_quotient = dividend.high / divisor.low;
        const auto high_remainder = dividend.high % divisor.low;
        std::uint64_t remainder;
        const auto low_quotient = divide_word({high_remainder, dividend.low}, divisor.low, remainder);
        return {{high_quotient, low_quotient}, uint128::from(remainder)};
    }
    if (dividend < divisor)
        return {{}, dividend};

    const auto shift = std::countl_zero(divisor.high);
    const auto n = dividend << shift;
    const auto d = divisor << shift;
    const auto carry = shift == 0 ? 0 : dividend.high >> static_cast<unsigned>(64 - shift);
    std::uint64_t remainder;
    auto quotient = divide_word({carry, n.high}, d.high, remainder);
    // For a two-word dividend and divisor the normalized estimate exceeds the quotient by at most one.
    if (product(quotient, d.low) > uint128{remainder, n.low})
        --quotient;
    const auto multiple = product(quotient, divisor.low) + uint128{quotient * divisor.high, 0};
    return {uint128::from(quotient), dividend - multiple};
}

} // namespace int128_detail

inline uint128_division divide(uint128 dividend, uint128 divisor) noexcept {
    if (dividend.high == 0 && divisor.high == 0)
        return {uint128::from(dividend.low / divisor.low), uint128::from(dividend.low % divisor.low)};
#if defined(_MSC_VER) && !defined(__clang__) && defined(_M_X64)
    return int128_detail::divide_normalized<int128_detail::divide_word_intrinsic>(dividend, divisor);
#elif defined(__SIZEOF_INT128__) && !defined(_MSC_VER)
    __extension__ using native_uint128 = unsigned __int128;
    const auto n = (static_cast<native_uint128>(dividend.high) << 64U) | dividend.low;
    const auto d = (static_cast<native_uint128>(divisor.high) << 64U) | divisor.low;
    const auto q = n / d;
    const auto r = n % d;
    return {{static_cast<std::uint64_t>(q >> 64U), static_cast<std::uint64_t>(q)},
            {static_cast<std::uint64_t>(r >> 64U), static_cast<std::uint64_t>(r)}};
#else
    return int128_detail::divide_normalized<int128_detail::divide_word_portable>(dividend, divisor);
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
