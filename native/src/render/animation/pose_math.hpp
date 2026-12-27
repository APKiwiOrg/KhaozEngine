#pragma once

#include "../frame_math.hpp"
#include "lanes.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <span>

namespace khaoz::render::animation {

using quaternion = frame_vec4;
using matrix = std::array<float, 16>;

// The layout of khaoz_animation_pose and of JointPose.
struct pose {
    frame_vec3 translation{};
    quaternion rotation{0.0F, 0.0F, 0.0F, 1.0F};
    frame_vec3 scale{};
};

// Each function keeps the operation order of its .NET 10 counterpart. acos and sin are the portable ones.
quaternion normalize(quaternion value) noexcept;
quaternion multiply(quaternion left, quaternion right) noexcept;
quaternion inverse(quaternion value) noexcept;
quaternion slerp(quaternion from, quaternion to, float amount) noexcept;
frame_vec3 lerp(frame_vec3 from, frame_vec3 to, float amount, bool fused) noexcept;

// JointPose.Lerp.
pose blend(const pose& from, const pose& to, float amount, bool fused) noexcept;

// PoseBlend.ApplyAdditive.
pose add(const pose& base, const pose& sample, const pose& reference, float weight) noexcept;

// The row transform of frame_multiply, four lanes at once.
template <bool Fused> inline matrix product(const matrix& left, const matrix& right) noexcept {
    const lanes::four first = lanes::load(right.data());
    const lanes::four second = lanes::load(right.data() + 4);
    const lanes::four third = lanes::load(right.data() + 8);
    const lanes::four fourth = lanes::load(right.data() + 12);
    matrix result{};
    for (std::size_t row = 0; row < result.size(); row += 4) {
        lanes::four value = lanes::mul(first, lanes::splat(left[row]));
        value = lanes::multiply_add<Fused>(second, lanes::splat(left[row + 1]), value);
        value = lanes::multiply_add<Fused>(third, lanes::splat(left[row + 2]), value);
        value = lanes::multiply_add<Fused>(fourth, lanes::splat(left[row + 3]), value);
        lanes::store(result.data() + row, value);
    }
    return result;
}

// JointPose.ToMatrix as its two matrix products, and the same bits written out for each element.
matrix to_matrix_by_products(const pose& local, bool fused) noexcept;
matrix to_matrix(const pose& local, bool fused) noexcept;

} // namespace khaoz::render::animation
