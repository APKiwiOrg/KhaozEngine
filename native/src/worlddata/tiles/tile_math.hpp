#pragma once

#include "read_types.hpp"
#include "whole_number.hpp"

#include <cmath>
#include <compare>
#include <cstdint>
#include <optional>

namespace khaoz::fp {
class FpScope;
}

namespace khaoz::worlddata::tiles {

/// Tiles along one side of a region.
inline constexpr std::int32_t region_edge = 64;

struct tile_rect {
    std::int32_t x, z, width, height;
    bool operator==(const tile_rect&) const = default;
};

/// Unsigned 65-bit value, where `carry` counts 2^64.
struct wide65 {
    std::uint64_t low = 0;
    std::uint8_t carry = 0;

    bool operator==(const wide65&) const = default;
    std::strong_ordering operator<=>(const wide65& other) const noexcept {
        const auto high = carry <=> other.carry;
        return std::is_eq(high) ? low <=> other.low : high;
    }
};

[[nodiscard]] inline region_coord region_of(std::int32_t x, std::int32_t z) noexcept {
    const auto divide = [](std::int32_t value) { return value / region_edge - (value % region_edge < 0 ? 1 : 0); };
    return {divide(x), divide(z)};
}

/// Remainder in [0, divisor) for a positive divisor.
[[nodiscard]] inline std::int32_t floor_mod(std::int32_t value, std::int32_t divisor) noexcept {
    const auto remainder = value % divisor;
    return remainder < 0 ? remainder + divisor : remainder;
}

// cl 19.44 can compare the std::bit_cast of a wrapped unsigned number in a loop as if it had no sign.
[[nodiscard]] inline std::int32_t wrap_add(std::int32_t left, std::int32_t right) noexcept {
    return static_cast<std::int32_t>(static_cast<std::uint32_t>(left) + static_cast<std::uint32_t>(right));
}
[[nodiscard]] inline std::int32_t wrap_multiply(std::int32_t left, std::int32_t right) noexcept {
    return static_cast<std::int32_t>(static_cast<std::uint32_t>(left) * static_cast<std::uint32_t>(right));
}

/// Exclusive far edge, or nothing outside the signed 32-bit range.
[[nodiscard]] std::optional<std::int32_t> far_edge(std::int32_t origin, std::int32_t size) noexcept;

/// Rectangle from wide operands, or nothing when an origin, size or far edge leaves the signed 32-bit range.
[[nodiscard]] std::optional<tile_rect> checked_rect(std::int64_t x, std::int64_t z, std::int64_t width,
                                                    std::int64_t height) noexcept;

/// The IEEE 754-2019 minimum, as MathF.Min: NaN when either side is, and negative zero below positive zero.
[[nodiscard]] inline float minimum_f32(float left, float right) noexcept {
    if (std::isnan(left) || std::isnan(right))
        return std::isnan(left) ? left : right;
    if (left == right)
        return std::signbit(left) ? left : right;
    return left < right ? left : right;
}
/// The matching maximum, as MathF.Max.
[[nodiscard]] inline float maximum_f32(float left, float right) noexcept { return -minimum_f32(-left, -right); }

/// Exact for differences up to 2^32 - 1 in magnitude.
[[nodiscard]] wide65 square_sum(std::int64_t dx, std::int64_t dz) noexcept;

/// Exact for extents up to 2^32.
[[nodiscard]] wide65 area(std::uint64_t width, std::uint64_t height) noexcept;

[[nodiscard]] float tile_to_world_x(const fp::FpScope& scope, float tile_x, float tile_size) noexcept;
[[nodiscard]] float tile_to_world_z(const fp::FpScope& scope, float tile_z, float tile_size) noexcept;
[[nodiscard]] inline float world_to_tile_x(const fp::FpScope&, float world_x, float tile_size) noexcept {
    return world_x / tile_size;
}
[[nodiscard]] inline float world_to_tile_z(const fp::FpScope&, float world_z, float tile_size) noexcept {
    return -world_z / tile_size;
}
[[nodiscard]] inline double world_to_tile_x(const fp::FpScope&, double world_x, float tile_size) noexcept {
    return world_x / double{tile_size};
}
[[nodiscard]] inline double world_to_tile_z(const fp::FpScope&, double world_z, float tile_size) noexcept {
    return -world_z / double{tile_size};
}

} // namespace khaoz::worlddata::tiles
