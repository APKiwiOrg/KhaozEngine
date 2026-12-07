#pragma once

#include "common/fp_scope.hpp"

#include <cstdint>

namespace khaoz::worlddata::terrain {

struct point {
    float x;
    float z;
};

struct octave_settings {
    int32_t count = 4;
    float lacunarity = 2.0f;
    float gain = 0.5f;
};

enum class noise_kind : uint8_t { signed_value, turbulence };

float max_dotnet(float left, float right) noexcept;
float clamp_unit(float value) noexcept;
int32_t trunc_to_int(float value) noexcept;
int32_t floor_to_int(float value) noexcept;
int32_t add_wrapping(int32_t value, uint32_t increment) noexcept;

float smooth_step(const fp::FpScope& scope, float a, float b, float x) noexcept;
float hash2(const fp::FpScope& scope, int32_t gx, int32_t gz, int32_t seed) noexcept;
float value_noise(const fp::FpScope& scope, point position, int32_t seed) noexcept;
float octave_noise(const fp::FpScope& scope, point position, int32_t seed, octave_settings settings,
                   noise_kind kind) noexcept;

} // namespace khaoz::worlddata::terrain
