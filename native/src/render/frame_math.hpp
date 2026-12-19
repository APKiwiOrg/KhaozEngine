#pragma once

#include <array>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <span>

namespace khaoz::render {

using frame_vec3 = std::array<float, 3>;
using frame_vec4 = std::array<float, 4>;

constexpr frame_vec3 operator+(frame_vec3 a, frame_vec3 b) noexcept { return {a[0] + b[0], a[1] + b[1], a[2] + b[2]}; }

constexpr frame_vec3 operator-(frame_vec3 a, frame_vec3 b) noexcept { return {a[0] - b[0], a[1] - b[1], a[2] - b[2]}; }

constexpr frame_vec3 operator*(frame_vec3 v, float scale) noexcept {
    return {v[0] * scale, v[1] * scale, v[2] * scale};
}

constexpr frame_vec3 operator/(frame_vec3 v, float divisor) noexcept {
    return {v[0] / divisor, v[1] / divisor, v[2] / divisor};
}

constexpr frame_vec3 xyz(std::span<const float, 3> lanes) noexcept { return {lanes[0], lanes[1], lanes[2]}; }

constexpr float dot(frame_vec3 a, frame_vec3 b) noexcept { return (a[0] * b[0] + a[1] * b[1]) + (a[2] * b[2] + 0.0F); }

constexpr frame_vec3 cross(frame_vec3 a, frame_vec3 b) noexcept {
    return {a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]};
}

constexpr float anchor_relative(int64_t anchor, float origin, float local) noexcept {
    return static_cast<float>((static_cast<double>(anchor) - static_cast<double>(origin)) + static_cast<double>(local));
}

inline float frame_multiply_add(float a, float b, float c, bool fused) noexcept {
    return fused ? std::fma(a, b, c) : a * b + c;
}

inline frame_vec4 transform(frame_vec4 point, std::span<const float, 16> matrix, bool fused) noexcept {
    // System.Numerics MultiplyAddEstimate uses the caller runtime's FMA support.
    frame_vec4 result{};
    for (std::size_t lane = 0; lane < result.size(); ++lane) {
        float value = matrix[lane] * point[0];
        for (std::size_t row = 1; row < point.size(); ++row)
            value = frame_multiply_add(matrix[row * 4 + lane], point[row], value, fused);
        result[lane] = value;
    }
    return result;
}

} // namespace khaoz::render
