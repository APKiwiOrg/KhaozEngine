#include "clearance_probe.hpp"

#include "common/fp_scope.hpp"
#include "common/matrix_inverse.hpp"
#include "tile_math.hpp"

#include <cmath>
#include <cstddef>
#include <limits>
#include <optional>

namespace khaoz::worlddata::tiles {
namespace {

float multiply_add(float left, float right, float addend, bool fused) noexcept {
    return fused ? std::fma(left, right, addend) : left * right + addend;
}

/// A row vector times the matrix. The translation is a plain sum in either form.
vec3 transform(const vec3& point, const mat4& matrix, bool fused) noexcept {
    const auto& [x, y, z, translation] = matrix.rows;
    const auto along = [&](std::size_t axis) {
        const float sum = multiply_add(y[axis], point.y, x[axis] * point.x, fused);
        return multiply_add(z[axis], point.z, sum, fused) + translation[axis];
    };
    return {along(0), along(1), along(2)};
}

} // namespace

std::optional<mat4> invert(const fp::FpScope& scope, const mat4& matrix, runtime_math math) noexcept {
    if (const auto inverse = fp::invert_matrix(scope, matrix.rows, math))
        return mat4{*inverse};
    return std::nullopt;
}

planar_bounds clearance_world_bounds(const fp::FpScope&, const clearance_mesh& mesh, const mat4& to_world,
                                     runtime_math math) noexcept {
    constexpr float unbounded = std::numeric_limits<float>::infinity();
    const auto &low = mesh.lowest(), &high = mesh.highest();
    planar_bounds bounds{{unbounded, unbounded}, {-unbounded, -unbounded}};
    for (const float z : {low.z, high.z})
        for (const float y : {low.y, high.y})
            for (const float x : {low.x, high.x}) {
                const auto world = transform({x, y, z}, to_world, math.fused_steps);
                bounds.lowest = {minimum_f32(bounds.lowest.x, world.x), minimum_f32(bounds.lowest.z, world.z)};
                bounds.highest = {maximum_f32(bounds.highest.x, world.x), maximum_f32(bounds.highest.z, world.z)};
            }
    return bounds;
}

probe_result clearance_depth(const fp::FpScope& scope, const clearance_samples& subject, const mat4& subject_to_world,
                             const clearance_solid& obstacle, const mat4& obstacle_to_world, float tolerance,
                             runtime_math math) noexcept {
    const auto world_to_obstacle = invert(scope, obstacle_to_world, math);
    if (!world_to_obstacle)
        return {probe_outcome::singular_obstacle};
    probe_result deepest;
    float best = tolerance;
    for (const auto& sample : subject.points) {
        // One matrix for both steps would skip the rounding of the world point and give other depths.
        const auto world = transform(sample, subject_to_world, math.fused_steps);
        const float depth = depth_at(scope, obstacle, transform(world, *world_to_obstacle, math.fused_steps));
        if (depth > best) {
            best = depth;
            deepest = {probe_outcome::penetration, depth, world};
        }
    }
    return deepest;
}

} // namespace khaoz::worlddata::tiles
