#pragma once

#include "ground_shape.hpp"

namespace khaoz::worlddata::map {

/// A cell of the patch by its column and row.
struct patch_cell {
    std::int32_t x;
    std::int32_t z;
};

struct ground_vertex {
    lattice_address address;
    exact_point exact;
    float3 offset;
};

/// MapSurfaceVertexBuilder. Every call returns false when the exact numbers overflow.
class vertex_builder {
  public:
    vertex_builder(const fp::FpScope&, const validated_ground& ground, submission_anchor anchor) noexcept
        : ground_(ground), anchor_(anchor) {}

    bool corner(patch_cell at, ground_vertex& out) const noexcept;
    bool point_address(patch_cell cell, lattice_point point, lattice_address& out) const noexcept;
    bool midpoint(patch_cell cell, lattice_point point, const ground_vertex& first, const ground_vertex& second,
                  ground_vertex& out) const noexcept;

    /// A point at step of segments along one cell edge, between two boundary points of a parent.
    struct insertion {
        patch_cell cell;
        edge_run run;
        std::int32_t step;
        std::int32_t segments;
    };
    bool insert(const insertion& at, const ground_vertex& from, const ground_vertex& to,
                ground_vertex& out) const noexcept;
    bool insert_address(const insertion& at, lattice_address& out) const noexcept;
    bool centre(patch_cell cell, const lattice_triangle& parent, const std::array<const ground_vertex*, 3>& corners,
                ground_vertex& out) const noexcept;

  private:
    struct heights {
        exact_value exact;
        exact_value submitted;
    };
    bool corner_address(patch_cell at, lattice_address& out) const noexcept;
    bool address(patch_cell cell, half_cell step, std::int32_t denominator, lattice_address& out) const noexcept;
    bool place(const lattice_address& at, const heights& y, ground_vertex& out) const noexcept;

    const validated_ground& ground_;
    submission_anchor anchor_;
};

/// MapSurfaceCompiler.Anchor. The refusal is the frame's or the overflow of the exact numbers.
[[nodiscard]] std::variant<submission_anchor, refusal, exact_status>
submission_anchor_of(const validated_ground& ground) noexcept;

/// MapSurfaceGeometryAdmission.RequireSharedVertexHeight.
[[nodiscard]] std::optional<refusal> check_shared_vertex(const exact_point& expected, const ground_vertex& vertex,
                                                         patch_key_view patch) noexcept;

} // namespace khaoz::worlddata::map
