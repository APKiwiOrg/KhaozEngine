#include "noise.hpp"

#include <bit>
#include <cmath>
#include <limits>

namespace khaoz::worlddata::terrain {

float max_dotnet(float left, float right) noexcept {
    if (left == right)
        return std::signbit(left) ? right : left;
    return left > right || std::isnan(left) ? left : right;
}

float clamp_unit(float value) noexcept {
    if (value < 0.0f)
        return 0.0f;
    if (value > 1.0f)
        return 1.0f;
    return value;
}

int32_t trunc_to_int(float value) noexcept {
    if (std::isnan(value))
        return 0;
    if (value >= 0x1p31f)
        return std::numeric_limits<int32_t>::max();
    if (value <= -0x1p31f)
        return std::numeric_limits<int32_t>::min();
    return static_cast<int32_t>(value);
}

int32_t floor_to_int(float value) noexcept { return trunc_to_int(std::floor(value)); }

int32_t add_wrapping(int32_t value, uint32_t increment) noexcept {
    return std::bit_cast<int32_t>(static_cast<uint32_t>(value) + increment);
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): Matches the managed smoothstep operand order.
float smooth_step(const fp::FpScope&, float a, float b, float x) noexcept {
    if (a == b)
        return x < a ? 0.0f : 1.0f;
    const float t = clamp_unit((x - a) / (b - a));
    return t * t * (3.0f - 2.0f * t);
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): Matches the managed hash operand order.
float hash2(const fp::FpScope&, int32_t gx, int32_t gz, int32_t seed) noexcept {
    uint32_t hash = static_cast<uint32_t>(seed) * 0x9e3779b1u;
    hash ^= static_cast<uint32_t>(gx) * 0x85ebca77u;
    hash = std::rotl(hash, 13);
    hash ^= static_cast<uint32_t>(gz) * 0xc2b2ae3du;
    hash *= 0x27d4eb2fu;
    hash ^= hash >> 15u;
    return (static_cast<float>(hash) / 0x1p32f) * 2.0f - 1.0f;
}

float value_noise(const fp::FpScope& scope, point position, int32_t seed) noexcept {
    const int32_t x0 = floor_to_int(position.x);
    const int32_t z0 = floor_to_int(position.z);
    const float fx = position.x - static_cast<float>(x0);
    const float fz = position.z - static_cast<float>(z0);
    const float u = fx * fx * (3.0f - 2.0f * fx);
    const float v = fz * fz * (3.0f - 2.0f * fz);

    const int32_t x1 = add_wrapping(x0, 1u);
    const int32_t z1 = add_wrapping(z0, 1u);
    const float n00 = hash2(scope, x0, z0, seed);
    const float n10 = hash2(scope, x1, z0, seed);
    const float n01 = hash2(scope, x0, z1, seed);
    const float n11 = hash2(scope, x1, z1, seed);
    const float nx0 = n00 + (n10 - n00) * u;
    const float nx1 = n01 + (n11 - n01) * u;
    return nx0 + (nx1 - nx0) * v;
}

float octave_noise(const fp::FpScope& scope, point position, int32_t seed, octave_settings settings,
                   noise_kind kind) noexcept {
    float sum = 0.0f;
    float amp = 1.0f;
    float freq = 1.0f;
    float norm = 0.0f;
    for (int32_t octave = 0; octave < settings.count; ++octave) {
        const float value = value_noise(scope, {position.x * freq, position.z * freq},
                                        add_wrapping(seed, static_cast<uint32_t>(octave) * 1013u));
        sum += amp * (kind == noise_kind::turbulence ? std::abs(value) : value);
        norm += amp;
        amp *= settings.gain;
        freq *= settings.lacunarity;
    }
    return norm > 0.0f ? sum / norm : 0.0f;
}

} // namespace khaoz::worlddata::terrain
