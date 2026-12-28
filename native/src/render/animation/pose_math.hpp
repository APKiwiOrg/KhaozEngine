#pragma once

#include "../frame_math.hpp"
#include "lanes.hpp"

#include <array>

namespace khaoz::render::animation {

using quaternion = frame_vec4;
using matrix = std::array<float, 16>;

// The layout of khaoz_animation_pose and of JointPose.
struct pose {
    frame_vec3 translation{};
    quaternion rotation{0.0F, 0.0F, 0.0F, 1.0F};
    frame_vec3 scale{};
};

using lanes::form;

quaternion normalize(quaternion value) noexcept;
quaternion multiply(quaternion left, quaternion right) noexcept;

template <form Form> frame_vec3 lerp(const frame_vec3& from, const frame_vec3& to, float amount) noexcept;
template <form Form> matrix product(const matrix& left, const matrix& right) noexcept;
matrix to_matrix_by_products(const pose& local, bool fused) noexcept;
matrix to_matrix(const pose& local, bool fused) noexcept;

} // namespace khaoz::render::animation
