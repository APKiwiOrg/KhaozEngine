#pragma once

#include "khaoz/worlddata/tiles_read.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <optional>
#include <span>
#include <vector>

namespace khaoz::worlddata::tiles {

// The finest pitch, in mesh units.
inline constexpr float min_sample_pitch = 0.01F;

// The length of the longest .NET array, so the managed sampler cannot hold more points either.
inline constexpr uint32_t max_sample_count = 0x7fffffc7;

// Borrowed input with three indices per triangle.
struct mesh_view {
    std::span<const vec3> positions;
    std::span<const int32_t> indices;
};

struct mesh_result;

// An owned copy of a mesh that validate_mesh accepted, in its own frame.
class clearance_mesh {
  public:
    [[nodiscard]] std::span<const vec3> positions() const noexcept { return positions_; }
    [[nodiscard]] std::span<const int32_t> indices() const noexcept { return indices_; }
    // The corners of the box around every position, used or not. Negative zero sorts below positive zero.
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
    std::vector<int32_t> indices_;
    vec3 lowest_{}, highest_{};
};

// The reasons in the order of their checks. The first two concern the number of indices.
enum class mesh_fault : uint8_t { none, partial_triangle, no_triangles, position_not_finite, index_out_of_range };

// The mesh is present exactly when there is no fault.
struct mesh_result {
    std::optional<clearance_mesh> mesh;
    mesh_fault fault = mesh_fault::none;
    // The first position or index at fault, counted from zero in its own list. Zero for the other reasons.
    std::size_t element = 0;
};

struct clearance_samples {
    std::vector<vec3> points;
};

enum class sample_fault : uint8_t { none, pitch, too_many_points };

// The samples are present exactly when there is no fault.
struct samples_result {
    std::optional<clearance_samples> samples;
    sample_fault fault = sample_fault::none;
};

// Checks a mesh as the managed ClearanceMesh does and copies it.
[[nodiscard]] mesh_result validate_mesh(const fp::FpScope& scope, mesh_view input);

// The points of the managed ClearanceSamples in the same order. The pitch has to be finite and at least
// min_sample_pitch. A count past max_sample_count is refused before any storage.
[[nodiscard]] samples_result sample_mesh(const fp::FpScope& scope, const clearance_mesh& mesh, float pitch);

} // namespace khaoz::worlddata::tiles
