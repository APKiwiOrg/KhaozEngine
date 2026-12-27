#pragma once

#include <array>
#include <optional>

namespace khaoz::fp {

class FpScope;

using matrix_rows = std::array<std::array<float, 4>, 4>;

struct runtime_math {
    /// Whether a vector multiply-add rounds once.
    bool fused_steps;
    /// Whether Matrix4x4.Invert takes its SSE form instead of the cofactor form.
    bool sse_inverse;
};

/// A zero determinant returns no inverse. A NaN determinant propagates NaN as in Matrix4x4.Invert.
[[nodiscard]] std::optional<matrix_rows> invert_matrix(const FpScope& scope, const matrix_rows& matrix,
                                                       runtime_math math) noexcept;

} // namespace khaoz::fp
