#pragma once

#include "render/frame_math.hpp"
#include "tables.hpp"

// The matrix tests of the loader of today, which are those of .NET.
namespace khaoz::render::gltf {

// Finite, with a fourth row of exactly 0 0 0 1.
[[nodiscard]] bool affine(const matrix_values& matrix) noexcept;
// Matrix4x4.Invert finds an inverse.
[[nodiscard]] bool invertible(const matrix_values& matrix) noexcept;
// Matrix4x4.Decompose finds a scale, a rotation and a translation, which a skew does not have.
[[nodiscard]] bool decomposable(const matrix_values& matrix) noexcept;

struct joint_pose {
    frame_vec3 translation;
    frame_vec4 rotation{0, 0, 0, 1};
    frame_vec3 scale{1, 1, 1};
};

[[nodiscard]] joint_pose pose_from_matrix(const matrix_values& matrix) noexcept;

} // namespace khaoz::render::gltf
