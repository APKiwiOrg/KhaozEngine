#include "map_number_cases.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <cstdlib>
#include <ostream>

namespace map_number_tests {
namespace {

struct fraction {
    std::int64_t n;
    std::int64_t d;
};

constexpr std::array<fraction, 18> borders{{
    {0, 1},
    {1, 1},
    {-1, 1},
    {INT64_MIN, 1},
    {INT64_MAX, 1},
    {INT64_MIN + 1, 1},
    {INT64_MAX - 1, 1},
    {1, INT64_MAX},
    {-1, INT64_MAX},
    {1, INT64_MAX - 1},
    {INT64_MAX - 1, INT64_MAX},
    {INT64_MIN, INT64_MAX},
    {-3, 2},
    {3, 2},
    {16777217, 16777216},
    {16777219, 16777216},
    {33554431, 16777216},
    {INT64_MAX, INT64_MAX},
}};
constexpr std::array<std::uint32_t, 19> float_borders{
    0,          0x80000000, 1,          0x80000001, 0x007fffff, 0x00800000, 0x7f800000,
    0xff800000, 0x7fc00001, 0x20800000, 0x20000000, 0x5effffff, 0x5f000000, 0xdf000000,
    0x5f000001, 0x3f800000, 0x3f800001, 0x3f7fffff, 0x7f7fffff,
};

std::uint64_t next(std::uint64_t& state) noexcept {
    state ^= state >> 12U;
    state ^= state << 25U;
    state ^= state >> 27U;
    return state * 2685821657736338717ULL;
}

fraction float_pair(std::uint32_t bits) noexcept {
    const auto exponent = 90 + static_cast<int>((bits >> 23U) % 68) - 150;
    const auto magnitude = static_cast<std::int64_t>((bits & 0x7fffffU) | 0x800000U);
    const auto n = (bits >> 31U) != 0 ? -magnitude : magnitude;
    return {exponent >= 0 ? n * (static_cast<std::int64_t>(std::uint64_t{1} << static_cast<unsigned>(exponent))) : n,
            exponent < 0 ? static_cast<std::int64_t>(std::uint64_t{1} << static_cast<unsigned>(-exponent)) : 1};
}

fraction pair(std::string_view kind, std::uint64_t& state, int index) {
    const auto a = next(state), b = next(state);
    if (kind == "lattice")
        return {static_cast<std::int64_t>(a % 2097153) - 1048576, static_cast<std::int64_t>(b % 64) + 1};
    if (kind == "binary32") {
        const auto raw = float_pair(static_cast<std::uint32_t>(a));
        const auto zero_bits =
            std::min(std::countr_zero(magnitude(raw.n)), std::countr_zero(static_cast<std::uint64_t>(raw.d)));
        const auto common = static_cast<std::int64_t>(std::uint64_t{1} << static_cast<unsigned>(zero_bits));
        return {raw.n / common, raw.d / common};
    }
    if (kind == "grid")
        return {static_cast<std::int64_t>(a % 2097152000001) - 1048576000000, 1048576};
    if (kind == "full")
        return {std::bit_cast<std::int64_t>(a), static_cast<std::int64_t>((b >> 1U) | 1U)};
    REQUIRE(kind == "borders");
    return borders[static_cast<std::size_t>(index) % borders.size()];
}

exact_value value(std::int64_t n, std::int64_t d) noexcept {
    exact_value result;
    if (exact_value::make(n, d, result) != exact_status::ok)
        std::abort();
    return result;
}

} // namespace

std::int64_t inputs::raw_denominator() const noexcept {
    if (step % 7 == 0)
        return 0;
    if (step % 7 == 1)
        return -da;
    if (step % 7 == 2 && step % 19 == 2)
        return INT64_MIN;
    return da;
}

exact_value inputs::first() const noexcept { return value(a, da); }
exact_value inputs::second() const noexcept { return value(b, db); }
exact_value inputs::third() const noexcept { return value(c, dc); }

inputs generate(std::string_view kind, std::uint64_t seed, int index) {
    std::uint64_t state = seed + static_cast<std::uint64_t>(index) * 0x9e3779b97f4a7c15ULL;
    const auto raw = kind == "borders" ? float_borders[static_cast<std::size_t>(index) % float_borders.size()]
                                       : static_cast<std::uint32_t>(next(state));
    const auto operands = kind == "raw-bits" ? std::string_view{"lattice"} : kind;
    const auto a = pair(operands, state, index);
    const auto b = pair(operands, state, index + index / static_cast<int>(borders.size()));
    const auto c = pair(operands, state, index * 7 + 2);
    const auto bits =
        kind == "borders" || kind == "raw-bits" ? raw : std::bit_cast<std::uint32_t>(value(a.n, a.d).to_single());
    return {a.n, a.d, b.n, b.d, c.n, c.d, bits, index};
}

int width(std::string_view op) noexcept {
    return op == "edge" || op == "plane" ? 128 : op.starts_with("wide-") ? 74 : 14;
}

} // namespace map_number_tests
