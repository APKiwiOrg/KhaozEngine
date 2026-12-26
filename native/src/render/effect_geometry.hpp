#pragma once

#include "frame_math.hpp"

#include <array>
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

struct billboard_basis {
    frame_vec3 right;
    frame_vec3 up;
};

inline billboard_basis effect_billboard_basis(frame_vec3 forward) noexcept {
    const auto facing = effect_forward(forward);
    const auto candidate = cross({0.0F, 1.0F, 0.0F}, facing);
    const auto right = length_squared(candidate) < 1e-8F ? frame_vec3{1.0F, 0.0F, 0.0F} : effect_unit(candidate);
    return {right, effect_unit(cross(facing, right))};
}

struct billboard_vertex {
    frame_vec3 position;
    std::array<float, 2> uv;
    frame_vec4 color;
};

inline std::array<billboard_vertex, 6> billboard_quad(frame_vec3 center, float size, billboard_basis basis,
                                                      frame_vec4 uv, frame_vec4 color) noexcept {
    const auto right = basis.right * size;
    const auto up = basis.up * size;
    const billboard_vertex bl{center - right - up, {uv[0], uv[1]}, color};
    const billboard_vertex br{center + right - up, {uv[2], uv[1]}, color};
    const billboard_vertex tl{center - right + up, {uv[0], uv[3]}, color};
    const billboard_vertex tr{center + right + up, {uv[2], uv[3]}, color};
    return {bl, br, tl, br, tr, tl};
}

} // namespace khaoz::render
