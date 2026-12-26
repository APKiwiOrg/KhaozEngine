#include "common/fp_scope.hpp"
#include "khaoz/worlddata/tiles_read.hpp"
#include "vector_math.hpp"
#include "worlddata/math/portable_math.hpp"

#include <array>
#include <cmath>
#include <cstddef>

namespace khaoz::worlddata::tiles {
namespace {

// Not the multiply of placement.cpp, whose matrices equal the managed ones without a fused sum. .NET adds the terms
// with MultiplyAdd, which fuses on ARM64 and on x64 with FMA:
// https://github.com/dotnet/runtime/blob/v10.0.16/src/libraries/System.Private.CoreLib/src/System/Numerics/Vector4.cs
world_matrix multiply(const world_matrix& left, const world_matrix& right) noexcept {
    world_matrix product{};
    for (std::size_t row = 0; row < 4; ++row)
        for (std::size_t column = 0; column < 4; ++column) {
            float sum = right.rows[0][column] * left.rows[row][0];
            for (std::size_t term = 1; term < 4; ++term)
                sum = std::fma(right.rows[term][column], left.rows[row][term], sum);
            product.rows[row][column] = sum;
        }
    return product;
}

/// The normal is the Y axis of the plant. The other two are square to it.
world_matrix alignment_to(const fp::FpScope& scope, const vec3& normal) noexcept {
    const vec3 reference = std::abs(normal.y) > 0.999F ? vec3{0.0F, 0.0F, 1.0F} : vec3{0.0F, 1.0F, 0.0F};
    const vec3 right = normalize(scope, cross(scope, reference, normal));
    const vec3 forward = normalize(scope, cross(scope, right, normal));
    return {{{{right.x, right.y, right.z, 0.0F},
              {normal.x, normal.y, normal.z, 0.0F},
              {forward.x, forward.y, forward.z, 0.0F},
              {0.0F, 0.0F, 0.0F, 1.0F}}}};
}

} // namespace

world_matrix cover_transform(const fp::FpScope& scope, const cover_instance& row) noexcept {
    const float sine = math::sinf(row.yaw_radians), cosine = math::cosf(row.yaw_radians);
    const world_matrix scaled{{{{row.scale, 0.0F, 0.0F, 0.0F},
                                {0.0F, row.scale, 0.0F, 0.0F},
                                {0.0F, 0.0F, row.scale, 0.0F},
                                {0.0F, 0.0F, 0.0F, 1.0F}}}};
    const world_matrix turned{{{{cosine, 0.0F, -sine, 0.0F},
                                {0.0F, 1.0F, 0.0F, 0.0F},
                                {sine, 0.0F, cosine, 0.0F},
                                {0.0F, 0.0F, 0.0F, 1.0F}}}};
    const world_matrix moved{{{{1.0F, 0.0F, 0.0F, 0.0F},
                               {0.0F, 1.0F, 0.0F, 0.0F},
                               {0.0F, 0.0F, 1.0F, 0.0F},
                               {row.position.x, row.position.y, row.position.z, 1.0F}}}};
    return multiply(multiply(multiply(scaled, turned), alignment_to(scope, row.normal)), moved);
}

} // namespace khaoz::worlddata::tiles
