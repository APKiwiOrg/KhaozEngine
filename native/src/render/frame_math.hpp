#pragma once

#include <algorithm>
#include <array>
#include <cmath>
#include <concepts>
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

constexpr std::size_t frame_key_bucket(uint64_t key, std::size_t mask) noexcept {
    key ^= key >> 33U;
    key *= UINT64_C(0xff51afd7ed558ccd);
    key ^= key >> 33U;
    return static_cast<std::size_t>(key) & mask;
}

constexpr float anchor_relative(int64_t anchor, float origin, float local) noexcept {
    return static_cast<float>((static_cast<double>(anchor) - static_cast<double>(origin)) + static_cast<double>(local));
}

// Math.Min and Math.Max of .NET return a NaN operand where the std forms can drop it.
template <std::floating_point Real> Real managed_min(Real left, Real right) noexcept {
    return left < right || std::isnan(left) ? left : right;
}
template <std::floating_point Real> Real managed_max(Real left, Real right) noexcept {
    return left > right || std::isnan(left) ? left : right;
}

// System.Single.Equals, for which NaN equals NaN.
inline bool managed_equal(float left, float right) noexcept {
    return left == right || (std::isnan(left) && std::isnan(right));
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

inline std::array<float, 16> frame_multiply(std::span<const float, 16> left, std::span<const float, 16> right,
                                            bool fused) noexcept {
    std::array<float, 16> result{};
    for (std::size_t i = 0; i < result.size(); i += 4) {
        const auto product = transform({left[i], left[i + 1], left[i + 2], left[i + 3]}, right, fused);
        std::ranges::copy(product, result.begin() + static_cast<std::ptrdiff_t>(i));
    }
    return result;
}

} // namespace khaoz::render
