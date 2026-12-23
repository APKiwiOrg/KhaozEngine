#pragma once

#include "clearance_solid.hpp"
#include "placement.hpp"

#include <cstdint>
#include <optional>

namespace khaoz::worlddata::tiles {

/// Which managed arithmetic to repeat. The caller finds it, and W7 removes it with the managed check and the SSE form.
struct runtime_math {
    /// Whether a vector multiply-add rounds once.
    bool fused_steps;
    /// Whether Matrix4x4.Invert takes its SSE form instead of the cofactor form.
    bool sse_inverse;
};

/// In world metres. The managed bounds hold z as Y.
struct planar_bounds {
    planar_point lowest, highest;
};

enum class probe_outcome : std::uint8_t { clear, penetration, singular_obstacle };

/// The depth and the point are zero without a penetration.
struct probe_result {
    probe_outcome outcome = probe_outcome::clear;
    float depth = 0.0F;
    vec3 world_point{};
};

/// Nothing for a determinant of zero. A NaN determinant gives a matrix of NaN, as in Matrix4x4.Invert.
[[nodiscard]] std::optional<mat4> invert(const fp::FpScope& scope, const mat4& matrix, runtime_math math) noexcept;

/// The extent of the eight corners of the mesh bounds in the world. A NaN corner makes its axis NaN.
[[nodiscard]] planar_bounds clearance_world_bounds(const fp::FpScope& scope, const clearance_mesh& mesh,
                                                   const mat4& to_world, runtime_math math) noexcept;

/// The deepest sample past the tolerance, the first one on a tie. A singular obstacle fails even without samples.
[[nodiscard]] probe_result clearance_depth(const fp::FpScope& scope, const clearance_samples& subject,
                                           const mat4& subject_to_world, const clearance_solid& obstacle,
                                           const mat4& obstacle_to_world, float tolerance, runtime_math math) noexcept;

} // namespace khaoz::worlddata::tiles
