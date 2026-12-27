#pragma once

#include "../frame_math.hpp"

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

// JointPose.ToMatrix as its two matrix products, and the same bits written out for each element.
matrix to_matrix_by_products(const pose& local, bool fused) noexcept;
matrix to_matrix(const pose& local, bool fused) noexcept;

} // namespace khaoz::render::animation
