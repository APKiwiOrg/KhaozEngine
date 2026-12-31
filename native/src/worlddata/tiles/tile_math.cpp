#include "tile_math.hpp"

#include "common/fp_scope.hpp"

#include <bit>
#include <cmath>
#include <limits>

namespace khaoz::worlddata::tiles {

namespace {

bool fits_i32(std::int64_t value) noexcept {
    return value >= std::numeric_limits<std::int32_t>::min() && value <= std::numeric_limits<std::int32_t>::max();
}

std::uint64_t magnitude(std::int64_t value) noexcept {
    const auto bits = static_cast<std::uint64_t>(value);
    return value < 0 ? std::uint64_t{0} - bits : bits;
}

} // namespace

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

} // namespace khaoz::worlddata::tiles
