#include "clearance_geometry.hpp"

#include "common/fp_scope.hpp"
#include "tile_math.hpp"

#include <cmath>
#include <limits>
#include <utility>

namespace khaoz::worlddata::tiles {
namespace {

constexpr float unbounded = std::numeric_limits<float>::infinity();

vec3 offset(const vec3& from, const vec3& to) noexcept { return {to.x - from.x, to.y - from.y, to.z - from.z}; }

float distance(const fp::FpScope& scope, const vec3& from, const vec3& to) noexcept {
    return length(scope, offset(from, to));
}

/// At least one step. .NET 10 converts NaN to zero and saturates, and C++ defines neither.
std::int32_t step_count(float span, float pitch) noexcept {
    constexpr auto most = std::numeric_limits<std::int32_t>::max();
    const double steps = std::ceil(double{span} / double{pitch});
    if (std::isnan(steps) || steps <= 1.0)
        return 1;
    return steps < double{most} ? static_cast<std::int32_t>(steps) : most;
}

longest_edge find_longest(const fp::FpScope& scope, const std::array<vec3, 3>& corners) noexcept {
    const auto& [a, b, c] = corners;
    const float ab = distance(scope, a, b), bc = distance(scope, b, c), ca = distance(scope, c, a);
    if (ab >= bc && ab >= ca)
        return {a, b, c, ab};
    if (bc >= ca)
        return {b, c, a, bc};
    return {c, a, b, ca};
}

bool is_finite(const vec3& value) noexcept {
    return std::isfinite(value.x) && std::isfinite(value.y) && std::isfinite(value.z);
}

} // namespace

mesh_result validate_mesh(const fp::FpScope&, mesh_view input) {
    if (input.indices.size() % 3 != 0)
        return {std::nullopt, mesh_fault::partial_triangle};
    if (input.indices.empty())
        return {std::nullopt, mesh_fault::no_triangles};

    clearance_mesh mesh;
    mesh.positions_.assign(input.positions.begin(), input.positions.end());
    auto &low = mesh.lowest_, &high = mesh.highest_;
    low = {unbounded, unbounded, unbounded};
    high = {-unbounded, -unbounded, -unbounded};
    for (std::size_t i = 0; i < mesh.positions_.size(); ++i) {
        const auto& position = mesh.positions_[i];
        if (!is_finite(position))
            return {std::nullopt, mesh_fault::position_not_finite, i};
        low = {minimum_f32(low.x, position.x), minimum_f32(low.y, position.y), minimum_f32(low.z, position.z)};
        high = {maximum_f32(high.x, position.x), maximum_f32(high.y, position.y), maximum_f32(high.z, position.z)};
    }

    mesh.indices_.assign(input.indices.begin(), input.indices.end());
    for (std::size_t i = 0; i < mesh.indices_.size(); ++i)
        if (mesh.indices_[i] < 0 || static_cast<std::size_t>(mesh.indices_[i]) >= mesh.positions_.size())
            return {std::nullopt, mesh_fault::index_out_of_range, i};
    return {std::move(mesh)};
}

bool is_sample_pitch(float pitch) noexcept { return pitch >= min_sample_pitch && std::isfinite(pitch); }

triangle_samples lay_out(const fp::FpScope& scope, const std::array<vec3, 3>& corners, float pitch) noexcept {
    const auto edge = find_longest(scope, corners);
    if (edge.length == 0.0F)
        return {edge, pitch, 0, 0, 0};
    const auto across = cross(scope, offset(edge.start, edge.end), offset(edge.start, edge.apex));
    const float height = length(scope, across) / edge.length;
    return {edge, pitch, step_count(height, pitch), step_count(distance(scope, edge.start, edge.apex), pitch),
            step_count(distance(scope, edge.end, edge.apex), pitch)};
}

sample_row row_at(const fp::FpScope& scope, const triangle_samples& layout, std::int32_t row) noexcept {
    const auto& [start, end, apex, longest] = layout.edge;
    const float weight = static_cast<float>(row) / static_cast<float>(layout.rows);
    return {blend(scope, start, apex, weight), blend(scope, end, apex, weight),
            step_count(longest * (1.0F - weight), layout.pitch)};
}

std::optional<std::uint32_t> count_samples(const fp::FpScope& scope, const clearance_mesh& mesh, float pitch) noexcept {
    std::uint64_t count = 0;
    for (std::size_t ordinal = 0; ordinal < mesh.triangle_count(); ++ordinal) {
        const auto layout = lay_out(scope, mesh.triangle(ordinal), pitch);
        if (layout.rows == 0)
            ++count;
        else
            count += std::uint64_t{1} + static_cast<std::uint32_t>(layout.start_steps - 1) +
                     static_cast<std::uint32_t>(layout.end_steps - 1);
        // A row holds two points at least, which refuses an overflowing height before the walk over its rows.
        if (count + std::uint64_t{2} * static_cast<std::uint32_t>(layout.rows) > max_sample_count)
            return std::nullopt;
        for (std::int32_t row = 0; row < layout.rows; ++row) {
            count += std::uint64_t{1} + static_cast<std::uint32_t>(row_at(scope, layout, row).steps);
            if (count > max_sample_count)
                return std::nullopt;
        }
    }
    return static_cast<std::uint32_t>(count);
}

samples_result sample_mesh(const fp::FpScope& scope, const clearance_mesh& mesh, float pitch) {
    if (!is_sample_pitch(pitch))
        return {std::nullopt, sample_fault::pitch};
    const auto count = count_samples(scope, mesh, pitch);
    if (!count)
        return {std::nullopt, sample_fault::too_many_points};
    clearance_samples samples;
    samples.points.reserve(*count);
    for_each_sample(scope, mesh, pitch, [&](const vec3& point) { samples.points.push_back(point); });
    return {std::move(samples)};
}

} // namespace khaoz::worlddata::tiles
