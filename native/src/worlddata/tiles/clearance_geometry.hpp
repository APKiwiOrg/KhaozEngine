#pragma once

#include "vector_math.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <optional>
#include <span>
#include <vector>

namespace khaoz::worlddata::tiles {

/// The finest pitch, in mesh units.
inline constexpr float min_sample_pitch = 0.01F;

/// The length of the longest .NET array, so the managed sampler cannot hold more points either.
inline constexpr std::uint32_t max_sample_count = 0x7fffffc7;

/// Borrowed input with three indices per triangle.
struct mesh_view {
    std::span<const vec3> positions;
    std::span<const std::int32_t> indices;
};

struct mesh_result;

/// An owned copy of a mesh that validate_mesh accepted, in its own frame.
class clearance_mesh {
  public:
    [[nodiscard]] std::span<const vec3> positions() const noexcept { return positions_; }
    [[nodiscard]] std::span<const std::int32_t> indices() const noexcept { return indices_; }
    /// The corners of the box around every position, used or not. Negative zero sorts below positive zero.
    [[nodiscard]] const vec3& lowest() const noexcept { return lowest_; }
    [[nodiscard]] const vec3& highest() const noexcept { return highest_; }

    [[nodiscard]] std::size_t triangle_count() const noexcept { return indices_.size() / 3; }
    [[nodiscard]] std::array<vec3, 3> triangle(std::size_t ordinal) const noexcept {
        const auto corner = [&](std::size_t side) {
            return positions_[static_cast<std::size_t>(indices_[ordinal * 3 + side])];
        };
        return {corner(0), corner(1), corner(2)};
    }

  private:
    friend mesh_result validate_mesh(const fp::FpScope& scope, mesh_view input);
    clearance_mesh() = default;

    std::vector<vec3> positions_;
    std::vector<std::int32_t> indices_;
    vec3 lowest_{}, highest_{};
};

/// The reasons in the order of their checks. The first two concern the number of indices.
enum class mesh_fault : std::uint8_t { none, partial_triangle, no_triangles, position_not_finite, index_out_of_range };

/// The mesh is present exactly when there is no fault.
struct mesh_result {
    std::optional<clearance_mesh> mesh;
    mesh_fault fault = mesh_fault::none;
    /// The first position or index at fault, counted from zero in its own list. Zero for the other reasons.
    std::size_t element = 0;
};

struct clearance_samples {
    std::vector<vec3> points;
};

enum class sample_fault : std::uint8_t { none, pitch, too_many_points };

/// The samples are present exactly when there is no fault.
struct samples_result {
    std::optional<clearance_samples> samples;
    sample_fault fault = sample_fault::none;
};

/// Checks a mesh as the managed ClearanceMesh does and copies it.
[[nodiscard]] mesh_result validate_mesh(const fp::FpScope& scope, mesh_view input);

/// Finite and at least min_sample_pitch.
[[nodiscard]] bool is_sample_pitch(float pitch) noexcept;

/// The number of points that for_each_sample visits, or nothing past max_sample_count. It walks rows, not points.
[[nodiscard]] std::optional<std::uint32_t> count_samples(const fp::FpScope& scope, const clearance_mesh& mesh,
                                                         float pitch) noexcept;

/// The points of the managed ClearanceSamples in the same order. A count past the limit is refused before any storage.
[[nodiscard]] samples_result sample_mesh(const fp::FpScope& scope, const clearance_mesh& mesh, float pitch);

/// A triangle named from its longest edge, which runs from start to end.
struct longest_edge {
    vec3 start, end, apex;
    float length;
};

/// No rows when every edge measures zero. The one sample is then the start.
struct triangle_samples {
    longest_edge edge;
    float pitch;
    std::int32_t rows, start_steps, end_steps;
};

struct sample_row {
    vec3 from, to;
    std::int32_t steps;
};

/// AB is the longest edge on a tie, then BC.
[[nodiscard]] triangle_samples lay_out(const fp::FpScope& scope, const std::array<vec3, 3>& corners,
                                       float pitch) noexcept;

/// The first row is the longest edge, and later ones move toward the apex without reaching it.
[[nodiscard]] sample_row row_at(const fp::FpScope& scope, const triangle_samples& layout, std::int32_t row) noexcept;

/// Both products round before they are added, so even a weight of zero can turn a negative zero positive.
[[nodiscard]] inline vec3 blend(const fp::FpScope&, const vec3& from, const vec3& to, float weight) noexcept {
    const float rest = 1.0F - weight;
    return {from.x * rest + to.x * weight, from.y * rest + to.y * weight, from.z * rest + to.z * weight};
}

/// Visits the points between two ends, without the ends.
template <typename Visit>
void visit_between(const fp::FpScope& scope, const vec3& from, const vec3& to, std::int32_t steps, Visit& visit) {
    for (std::int32_t step = 1; step < steps; ++step)
        visit(blend(scope, from, to, static_cast<float>(step) / static_cast<float>(steps)));
}

/// Calls visit(point) for each sample: the rows of a triangle, its apex, then the insides of its start and end sides.
/// The pitch has to pass is_sample_pitch. Nothing limits the points here, and an edge alone can hold two billion.
template <typename Visit>
void for_each_sample(const fp::FpScope& scope, const clearance_mesh& mesh, float pitch, Visit visit) {
    for (std::size_t ordinal = 0; ordinal < mesh.triangle_count(); ++ordinal) {
        const auto layout = lay_out(scope, mesh.triangle(ordinal), pitch);
        const auto& edge = layout.edge;
        if (layout.rows == 0) {
            visit(edge.start);
            continue;
        }
        for (std::int32_t row = 0; row < layout.rows; ++row) {
            const auto [from, to, steps] = row_at(scope, layout, row);
            visit(from);
            visit_between(scope, from, to, steps, visit);
            visit(to);
        }
        visit(edge.apex);
        visit_between(scope, edge.start, edge.apex, layout.start_steps, visit);
        visit_between(scope, edge.end, edge.apex, layout.end_steps, visit);
    }
}

} // namespace khaoz::worlddata::tiles
