#pragma once

#include "ground_vertices.hpp"
#include "membership_demands.hpp"

#include <array>
#include <cstddef>
#include <functional>
#include <optional>
#include <span>

namespace khaoz::worlddata::map {

struct membership_parent_vertices {
    lattice_triangle topology;
    std::array<ground_vertex, 3> corners;
};

struct membership_lattice_vertex {
    lattice_address address;
    lattice_point from;
    lattice_point to;
    vertex_builder::insertion insertion;
};

class membership_patch_geometry {
  public:
    membership_patch_geometry(const fp::FpScope& scope, const validated_ground& patch,
                              submission_anchor anchor) noexcept;
    membership_patch_geometry(const fp::FpScope& scope, const validated_ground& patch, submission_anchor anchor,
                              std::span<const std::uint8_t> subdivisions) noexcept;

    [[nodiscard]] const surface_patch_view& patch() const noexcept { return patch_.patch(); }
    [[nodiscard]] bool corner(patch_cell cell, ground_vertex& value) const noexcept {
        return builder_.corner(cell, value);
    }
    [[nodiscard]] bool parents(patch_cell cell, std::span<membership_parent_vertices, max_cell_triangles> into,
                               std::size_t& count) const noexcept;
    [[nodiscard]] bool boundary(patch_cell cell, const membership_parent_vertices& parent,
                                std::span<ground_vertex, max_parent_children> into, std::size_t& count) const noexcept;
    [[nodiscard]] bool centre(patch_cell cell, const membership_parent_vertices& parent,
                              ground_vertex& into) const noexcept;
    [[nodiscard]] bool visit_addresses(patch_cell cell,
                                       const std::function<bool(const membership_lattice_vertex&)>& visit) const;
    [[nodiscard]] bool lift(patch_cell cell, const membership_lattice_vertex& vertex,
                            ground_vertex& into) const noexcept;

  private:
    [[nodiscard]] bool topology(patch_cell cell, cell_triangles& triangles, std::size_t& count) const noexcept;
    [[nodiscard]] std::int32_t segments(patch_cell cell, cell_edge edge) const noexcept;
    [[nodiscard]] bool point(patch_cell cell, lattice_point point, ground_vertex& into) const noexcept;

    const validated_ground& patch_;
    vertex_builder builder_;
    std::array<std::uint8_t, std::size_t{4} * 64 * 64> subdivisions_{};
    std::optional<std::span<const std::uint8_t>> borrowed_subdivisions_;
};

[[nodiscard]] bool patch_has_cell(const surface_patch_view& patch, patch_cell cell) noexcept;
[[nodiscard]] bool patch_present(const surface_patch_view& patch, patch_cell cell) noexcept;
[[nodiscard]] patch_cell patch_coordinates(const surface_patch_view& patch, std::int32_t slot) noexcept;
[[nodiscard]] bool membership_normal(const fp::FpScope& scope, const ground_vertex& a, const ground_vertex& b,
                                     const ground_vertex& c, bool upward = false) noexcept;

} // namespace khaoz::worlddata::map
