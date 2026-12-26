#pragma once

#include "frame_math.hpp"

#include <cmath>

namespace khaoz::render {

inline float length_squared(frame_vec3 value) noexcept { return dot(value, value); }

inline frame_vec3 effect_unit(frame_vec3 value) noexcept { return value / std::sqrt(length_squared(value)); }

inline frame_vec3 effect_forward(frame_vec3 forward) noexcept {
    return length_squared(forward) < 1e-12F ? frame_vec3{0.0F, 0.0F, -1.0F} : effect_unit(forward);
}

inline frame_vec3 effect_perpendicular(frame_vec3 axis) noexcept {
    const auto reference = std::abs(axis[1]) < 0.99F ? frame_vec3{0.0F, 1.0F, 0.0F} : frame_vec3{1.0F, 0.0F, 0.0F};
    return effect_unit(cross(reference, axis));
}

} // namespace khaoz::render
