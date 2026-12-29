#include "matrix_inverse.hpp"

#include "fp_scope.hpp"

#include <array>
#include <cmath>
#include <cstddef>
#include <limits>
#include <optional>

// Both inverses round where the two forms of Matrix4x4.Invert do in .NET 10, in Matrix4x4.Impl.cs of
// https://github.com/dotnet/runtime/tree/v10.0.16/src/libraries/System.Private.CoreLib/src/System/Numerics
namespace khaoz::fp {
namespace {

using axes = std::array<std::size_t, 3>;

/// The other three axes for each of the four.
constexpr std::array<axes, 4> other_axes{{{1, 2, 3}, {0, 2, 3}, {0, 1, 3}, {0, 1, 2}}};

float multiply_add(float left, float right, float addend, bool fused) noexcept {
    return fused ? std::fma(left, right, addend) : left * right + addend;
}

std::optional<matrix_rows> divide(matrix_rows adjugate, float determinant) noexcept {
    // The managed form of a test for zero, which lets NaN pass.
    if (std::abs(determinant) < std::numeric_limits<float>::denorm_min())
        return std::nullopt;
    const float scale = 1.0F / determinant;
    for (auto& row : adjugate)
        for (float& value : row)
            value *= scale;
    return adjugate;
}

std::optional<matrix_rows> invert_by_cofactors(const matrix_rows& matrix) noexcept {
    matrix_rows adjugate{};
    for (std::size_t column = 0; column < 4; ++column) {
        const auto& [lead, first, second] = other_axes[column];
        const auto minor = [&](std::size_t left, std::size_t right) {
            const auto &upper = matrix[first], &lower = matrix[second];
            return upper[left] * lower[right] - upper[right] * lower[left];
        };
        for (std::size_t row = 0; row < 4; ++row) {
            const auto& [a, b, c] = other_axes[row];
            const auto& factor = matrix[lead];
            const float cofactor = factor[a] * minor(b, c) - factor[b] * minor(a, c) + factor[c] * minor(a, b);
            adjugate[row][column] = (row + column) % 2 == 0 ? cofactor : -cofactor;
        }
    }
    const auto& top = matrix[0];
    const auto& [x, y, z, w] = adjugate;
    return divide(adjugate, top[0] * x[0] + top[1] * y[0] + top[2] * z[0] + top[3] * w[0]);
}

/// The DirectXMath form, which takes its minors from the columns and one product of each pair in a fused step.
std::optional<matrix_rows> invert_by_sse(const matrix_rows& matrix, bool fused) noexcept {
    constexpr std::array<axes, 4> column_order{{{1, 2, 3}, {0, 2, 3}, {3, 0, 1}, {2, 0, 1}}};
    matrix_rows adjugate{};
    for (std::size_t row = 0; row < 4; ++row) {
        const auto& [lead, first, second] = column_order[row];
        const auto at = [&](std::size_t axis, std::size_t column) { return matrix[axis][column]; };
        const auto minor = [&](std::size_t left, std::size_t right) {
            return multiply_add(-at(right, first), at(left, second), at(left, first) * at(right, second), fused);
        };
        for (std::size_t column = 0; column < 4; ++column) {
            const auto& [a, b, c] = other_axes[column];
            const float x = at(a, lead), y = at(b, lead), z = at(c, lead);
            adjugate[row][column] = (row + column) % 2 == 0
                                        ? multiply_add(-y, minor(a, c), x * minor(b, c), fused) + z * minor(a, b)
                                        : multiply_add(-z, minor(a, b), y * minor(a, c), fused) - x * minor(b, c);
        }
    }
    const auto& top = adjugate[0];
    const auto& [x, y, z, w] = matrix;
    return divide(adjugate, (top[0] * x[0] + top[1] * y[0]) + (top[2] * z[0] + top[3] * w[0]));
}

} // namespace

std::optional<matrix_rows> invert_matrix(const FpScope&, const matrix_rows& matrix, runtime_math math) noexcept {
    return math.sse_inverse ? invert_by_sse(matrix, math.fused_steps) : invert_by_cofactors(matrix);
}

} // namespace khaoz::fp
