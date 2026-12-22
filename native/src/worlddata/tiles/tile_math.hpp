#pragma once

#include "read_types.hpp"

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

[[nodiscard]] region_coord region_of(std::int32_t x, std::int32_t z) noexcept;

/// Remainder in [0, divisor) for a positive divisor.
[[nodiscard]] std::int32_t floor_mod(std::int32_t value, std::int32_t divisor) noexcept;

[[nodiscard]] std::int32_t wrap_add(std::int32_t left, std::int32_t right) noexcept;
[[nodiscard]] std::int32_t wrap_multiply(std::int32_t left, std::int32_t right) noexcept;

/// Exclusive far edge, or nothing outside the signed 32-bit range.
[[nodiscard]] std::optional<std::int32_t> far_edge(std::int32_t origin, std::int32_t size) noexcept;

/// Rectangle from wide operands, or nothing when an origin, size or far edge leaves the signed 32-bit range.
[[nodiscard]] std::optional<tile_rect> checked_rect(std::int64_t x, std::int64_t z, std::int64_t width,
                                                    std::int64_t height) noexcept;

/// Truncates toward zero, saturates past the signed 32-bit range and maps NaN to zero.
[[nodiscard]] std::int32_t truncate_i32(float value) noexcept;

/// The IEEE 754-2019 minimum, as MathF.Min: NaN when either side is, and negative zero below positive zero.
[[nodiscard]] float minimum_f32(float left, float right) noexcept;
/// The matching maximum, as MathF.Max.
[[nodiscard]] float maximum_f32(float left, float right) noexcept;

/// Exact for differences up to 2^32 - 1 in magnitude.
[[nodiscard]] wide65 square_sum(std::int64_t dx, std::int64_t dz) noexcept;

/// Exact for extents up to 2^32.
[[nodiscard]] wide65 area(std::uint64_t width, std::uint64_t height) noexcept;

[[nodiscard]] float tile_to_world_x(const fp::FpScope& scope, float tile_x, float tile_size) noexcept;
[[nodiscard]] float tile_to_world_z(const fp::FpScope& scope, float tile_z, float tile_size) noexcept;
[[nodiscard]] float world_to_tile_x(const fp::FpScope& scope, float world_x, float tile_size) noexcept;
[[nodiscard]] float world_to_tile_z(const fp::FpScope& scope, float world_z, float tile_size) noexcept;
[[nodiscard]] double world_to_tile_x(const fp::FpScope& scope, double world_x, float tile_size) noexcept;
[[nodiscard]] double world_to_tile_z(const fp::FpScope& scope, double world_z, float tile_size) noexcept;

} // namespace khaoz::worlddata::tiles
