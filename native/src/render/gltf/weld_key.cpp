#include "weld_key.hpp"

#include "geometry_vertex.hpp"

#include <bit>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <random>

namespace khaoz::render::gltf {
namespace {

std::uint64_t mix(std::uint64_t value) noexcept {
    value = (value ^ (value >> 30U)) * UINT64_C(0xbf58476d1ce4e5b9);
    value = (value ^ (value >> 27U)) * UINT64_C(0x94d049bb133111eb);
    return value ^ (value >> 31U);
}

std::uint64_t process_seed() {
    static const auto seed = [] {
        std::random_device random;
        const auto high = std::uint64_t{random()} << 32U;
        return high ^ std::uint64_t{random()};
    }();
    return seed;
}

} // namespace

std::int64_t quantize_weld_lane(float value, float scale) noexcept {
    const float rounded = std::nearbyint(value * scale);
    if (std::isnan(rounded))
        return 0;
    if (rounded >= 0x1p63F)
        return std::numeric_limits<std::int64_t>::max();
    if (rounded <= -0x1p63F)
        return std::numeric_limits<std::int64_t>::min();
    return static_cast<std::int64_t>(rounded);
}

weld_key::weld_key(const mesh_corner& corner) noexcept : normal_(corner.has_normal), paint_(corner.has_color) {
    const auto& value = corner.value;
    for (std::size_t axis = 0; axis < 3; ++axis) {
        values_[axis] = quantize_weld_lane(value.position[axis], 1e4F);
        if (normal_)
            values_[3 + axis] = quantize_weld_lane(value.normal[axis], 1e3F);
    }
    values_[6] = quantize_weld_lane(value.uv[0], 1e4F);
    values_[7] = quantize_weld_lane(value.uv[1], 1e4F);
    for (std::size_t lane = 0; lane < 4; ++lane)
        values_[8 + lane] =
            paint_ ? quantize_weld_lane(value.color[lane], 1e3F) : std::bit_cast<std::int32_t>(value.color[lane]);
}

std::uint32_t weld_key::hash() const { return hash(process_seed()); }

std::uint32_t weld_key::hash(std::uint64_t seed) const noexcept {
    const auto flags = std::uint64_t{normal_} | (std::uint64_t{paint_} << 1U);
    auto state = mix(seed ^ flags);
    for (const auto lane : values_)
        state = mix(state ^ static_cast<std::uint64_t>(lane));
    return static_cast<std::uint32_t>(state);
}

} // namespace khaoz::render::gltf
