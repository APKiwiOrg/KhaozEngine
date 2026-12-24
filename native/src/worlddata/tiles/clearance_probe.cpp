#include "clearance_probe.hpp"

#include "common/fp_scope.hpp"
#include "tile_math.hpp"

#include <array>
#include <cmath>
#include <cstddef>
#include <limits>

// Both inverses round where the two forms of Matrix4x4.Invert do in .NET 10, in Matrix4x4.Impl.cs of
// https://github.com/dotnet/runtime/tree/v10.0.16/src/libraries/System.Private.CoreLib/src/System/Numerics
namespace khaoz::worlddata::tiles {
namespace {

using axes = std::array<std::size_t, 3>;

/// The other three axes for each of the four.
constexpr std::array<axes, 4> other_axes{{{1, 2, 3}, {0, 2, 3}, {0, 1, 3}, {0, 1, 2}}};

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

std::optional<mat4> divide(mat4 adjugate, float determinant) noexcept {
    // The managed form of a test for zero, which lets NaN pass.
    if (std::abs(determinant) < std::numeric_limits<float>::denorm_min())
        return std::nullopt;
    const float scale = 1.0F / determinant;
    for (auto& row : adjugate.rows)
        for (float& value : row)
            value *= scale;
    return adjugate;
}

std::optional<mat4> invert_by_cofactors(const mat4& matrix) noexcept {
    mat4 adjugate{};
    for (std::size_t column = 0; column < 4; ++column) {
        const auto& [lead, first, second] = other_axes[column];
        const auto minor = [&](std::size_t left, std::size_t right) {
            const auto &upper = matrix.rows[first], &lower = matrix.rows[second];
            return upper[left] * lower[right] - upper[right] * lower[left];
        };
        for (std::size_t row = 0; row < 4; ++row) {
            const auto& [a, b, c] = other_axes[row];
            const auto& factor = matrix.rows[lead];
            const float cofactor = factor[a] * minor(b, c) - factor[b] * minor(a, c) + factor[c] * minor(a, b);
            adjugate.rows[row][column] = (row + column) % 2 == 0 ? cofactor : -cofactor;
        }
    }
    const auto& top = matrix.rows[0];
    const auto& [x, y, z, w] = adjugate.rows;
    return divide(adjugate, top[0] * x[0] + top[1] * y[0] + top[2] * z[0] + top[3] * w[0]);
}

/// The DirectXMath form, which takes its minors from the columns and one product of each pair in a fused step.
std::optional<mat4> invert_by_sse(const mat4& matrix, bool fused) noexcept {
    constexpr std::array<axes, 4> column_order{{{1, 2, 3}, {0, 2, 3}, {3, 0, 1}, {2, 0, 1}}};
    mat4 adjugate{};
    for (std::size_t row = 0; row < 4; ++row) {
        const auto& [lead, first, second] = column_order[row];
        const auto at = [&](std::size_t axis, std::size_t column) { return matrix.rows[axis][column]; };
        const auto minor = [&](std::size_t left, std::size_t right) {
            return multiply_add(-at(right, first), at(left, second), at(left, first) * at(right, second), fused);
        };
        for (std::size_t column = 0; column < 4; ++column) {
            const auto& [a, b, c] = other_axes[column];
            const float x = at(a, lead), y = at(b, lead), z = at(c, lead);
            adjugate.rows[row][column] = (row + column) % 2 == 0
                                             ? multiply_add(-y, minor(a, c), x * minor(b, c), fused) + z * minor(a, b)
                                             : multiply_add(-z, minor(a, b), y * minor(a, c), fused) - x * minor(b, c);
        }
    }
    const auto& top = adjugate.rows[0];
    const auto& [x, y, z, w] = matrix.rows;
    return divide(adjugate, (top[0] * x[0] + top[1] * y[0]) + (top[2] * z[0] + top[3] * w[0]));
}

} // namespace

std::optional<mat4> invert(const fp::FpScope&, const mat4& matrix, runtime_math math) noexcept {
    return math.sse_inverse ? invert_by_sse(matrix, math.fused_steps) : invert_by_cofactors(matrix);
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
