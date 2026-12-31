#include "common/fp_scope.hpp"
#include "khaoz/worlddata/tiles_read.hpp"
#include "vector_math.hpp"
#include "worlddata/math/portable_math.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <cstddef>

namespace khaoz::worlddata::tiles {
namespace {

// Not the multiply of placement.cpp, whose matrices equal the managed ones without a fused sum. A plant's sums are
// fused on every processor, as FusedProduct of GroundCoverCandidateEvaluator.cs does.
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
struct plant_axes {
    vec3 right, normal, forward;
};

plant_axes axes_on(const fp::FpScope& scope, const vec3& normal) noexcept {
    const vec3 reference = std::abs(normal.y) > 0.999F ? vec3{0.0F, 0.0F, 1.0F} : vec3{0.0F, 1.0F, 0.0F};
    const vec3 right = normalize(scope, cross(scope, reference, normal));
    return {right, normal, normalize(scope, cross(scope, right, normal))};
}

struct plant_turn {
    float sine, cosine;
};

world_matrix full_product(const cover_instance& row, const plant_axes& axes, const plant_turn& turn) noexcept {
    const auto [right, normal, forward] = axes;
    const auto [sine, cosine] = turn;
    const world_matrix scaled{{{{row.scale, 0.0F, 0.0F, 0.0F},
                                {0.0F, row.scale, 0.0F, 0.0F},
                                {0.0F, 0.0F, row.scale, 0.0F},
                                {0.0F, 0.0F, 0.0F, 1.0F}}}};
    const world_matrix turned{{{{cosine, 0.0F, -sine, 0.0F},
                                {0.0F, 1.0F, 0.0F, 0.0F},
                                {sine, 0.0F, cosine, 0.0F},
                                {0.0F, 0.0F, 0.0F, 1.0F}}}};
    const world_matrix aligned{{{{right.x, right.y, right.z, 0.0F},
                                 {normal.x, normal.y, normal.z, 0.0F},
                                 {forward.x, forward.y, forward.z, 0.0F},
                                 {0.0F, 0.0F, 0.0F, 1.0F}}}};
    const world_matrix moved{{{{1.0F, 0.0F, 0.0F, 0.0F},
                               {0.0F, 1.0F, 0.0F, 0.0F},
                               {0.0F, 0.0F, 1.0F, 0.0F},
                               {row.position.x, row.position.y, row.position.z, 1.0F}}}};
    return multiply(multiply(multiply(scaled, turned), aligned), moved);
}

/// The full product without its factors of zero and one. The zeros that it adds leave no negative zero.
world_matrix finite_product(const cover_instance& row, const plant_axes& axes, const plant_turn& turn) noexcept {
    const auto& [right, normal, forward] = axes;
    const float along = turn.cosine * row.scale, across = turn.sine * row.scale;
    const auto turned = [](float on_right, const vec3& to_right, float on_forward, const vec3& to_forward) {
        const auto sum = [&](float x, float z) { return std::fma(z, on_forward, x * on_right) + 0.0F; };
        return std::array{sum(to_right.x, to_forward.x), sum(to_right.y, to_forward.y), sum(to_right.z, to_forward.z),
                          0.0F};
    };
    const auto& at = row.position;
    return {{{turned(along, right, -across, forward),
              {normal.x * row.scale + 0.0F, normal.y * row.scale + 0.0F, normal.z * row.scale + 0.0F, 0.0F},
              turned(across, right, along, forward),
              {at.x + 0.0F, at.y + 0.0F, at.z + 0.0F, 1.0F}}}};
}

bool is_finite(const world_matrix& matrix) noexcept {
    return std::ranges::all_of(matrix.rows, [](const auto& line) {
        return std::ranges::all_of(line, [](float element) { return std::isfinite(element); });
    });
}

} // namespace

world_matrix cover_transform(const fp::FpScope& scope, const cover_instance& row) noexcept {
    const auto axes = axes_on(scope, row.normal);
    const plant_turn turn{math::sinf(row.yaw_radians), math::cosf(row.yaw_radians)};
    const auto matrix = finite_product(row, axes, turn);
    // A factor that is not finite reaches this matrix, and only beside one does a factor of zero count.
    return is_finite(matrix) ? matrix : full_product(row, axes, turn);
}

} // namespace khaoz::worlddata::tiles
