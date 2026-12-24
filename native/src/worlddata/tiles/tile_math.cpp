#include "tile_math.hpp"

#include "common/fp_scope.hpp"

#include <bit>
#include <cmath>
#include <limits>

namespace khaoz::worlddata::tiles {

namespace {

std::int32_t floor_divide(std::int32_t value, std::int32_t divisor) noexcept {
    return value / divisor - (value % divisor < 0 ? 1 : 0);
}

bool fits_i32(std::int64_t value) noexcept {
    return value >= std::numeric_limits<std::int32_t>::min() && value <= std::numeric_limits<std::int32_t>::max();
}

std::uint64_t magnitude(std::int64_t value) noexcept {
    const auto bits = static_cast<std::uint64_t>(value);
    return value < 0 ? std::uint64_t{0} - bits : bits;
}

} // namespace

region_coord region_of(std::int32_t x, std::int32_t z) noexcept {
    return {floor_divide(x, region_edge), floor_divide(z, region_edge)};
}

std::int32_t floor_mod(std::int32_t value, std::int32_t divisor) noexcept {
    const auto remainder = value % divisor;
    return remainder < 0 ? remainder + divisor : remainder;
}

std::int32_t wrap_add(std::int32_t left, std::int32_t right) noexcept {
    return std::bit_cast<std::int32_t>(static_cast<std::uint32_t>(left) + static_cast<std::uint32_t>(right));
}

std::int32_t wrap_multiply(std::int32_t left, std::int32_t right) noexcept {
    return std::bit_cast<std::int32_t>(static_cast<std::uint32_t>(left) * static_cast<std::uint32_t>(right));
}

std::optional<std::int32_t> far_edge(std::int32_t origin, std::int32_t size) noexcept {
    const auto edge = std::int64_t{origin} + size;
    return fits_i32(edge) ? std::optional(static_cast<std::int32_t>(edge)) : std::nullopt;
}

std::optional<tile_rect> checked_rect(std::int64_t x, std::int64_t z, std::int64_t width,
                                      std::int64_t height) noexcept {
    if (!fits_i32(x) || !fits_i32(z) || !fits_i32(width) || !fits_i32(height) || !fits_i32(x + width) ||
        !fits_i32(z + height))
        return std::nullopt;
    return tile_rect{static_cast<std::int32_t>(x), static_cast<std::int32_t>(z), static_cast<std::int32_t>(width),
                     static_cast<std::int32_t>(height)};
}

std::int32_t truncate_i32(float value) noexcept {
    if (std::isnan(value))
        return 0;
    if (value >= 0x1p31F)
        return std::numeric_limits<std::int32_t>::max();
    if (value < -0x1p31F)
        return std::numeric_limits<std::int32_t>::min();
    return static_cast<std::int32_t>(value);
}

float minimum_f32(float left, float right) noexcept {
    if (std::isnan(left) || std::isnan(right))
        return std::isnan(left) ? left : right;
    if (left == right)
        return std::signbit(left) ? left : right;
    return left < right ? left : right;
}

float maximum_f32(float left, float right) noexcept { return -minimum_f32(-left, -right); }

wide65 square_sum(std::int64_t dx, std::int64_t dz) noexcept {
    const auto x = magnitude(dx), z = magnitude(dz);
    const auto square = x * x, sum = square + z * z;
    return {sum, static_cast<std::uint8_t>(sum < square)};
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): Keeps width before height, as in TileRect.
wide65 area(std::uint64_t width, std::uint64_t height) noexcept {
    constexpr std::uint64_t low_limb = 0xffffffffU;
    const auto width_high = width >> 32U, height_high = height >> 32U;
    const auto width_low = width & low_limb, height_low = height & low_limb;
    const auto middle = width_high * height_low + height_high * width_low;
    return {(middle << 32U) + width_low * height_low, static_cast<std::uint8_t>(width_high * height_high)};
}

float tile_to_world_x(const fp::FpScope&, float tile_x, float tile_size) noexcept { return tile_x * tile_size; }
float tile_to_world_z(const fp::FpScope&, float tile_z, float tile_size) noexcept { return -tile_z * tile_size; }
float world_to_tile_x(const fp::FpScope&, float world_x, float tile_size) noexcept { return world_x / tile_size; }
float world_to_tile_z(const fp::FpScope&, float world_z, float tile_size) noexcept { return -world_z / tile_size; }
double world_to_tile_x(const fp::FpScope&, double world_x, float tile_size) noexcept {
    return world_x / double{tile_size};
}
double world_to_tile_z(const fp::FpScope&, double world_z, float tile_size) noexcept {
    return -world_z / double{tile_size};
}

} // namespace khaoz::worlddata::tiles
