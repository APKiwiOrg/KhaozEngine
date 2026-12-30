#pragma once

#include "terrain_feather_index.hpp"
#include "terrain_partition.hpp"

#include <cstdint>
#include <memory_resource>
#include <span>
#include <vector>

namespace khaoz::worlddata::map {

struct terrain_mesh_input {
    const terrain_canonical_face* face;
    terrain_coverage_view partition;
};

struct terrain_covered_face {
    std::size_t canonical;
    terrain_partition partition;
};

struct terrain_drawable_row {
    std::size_t ordinal;
    std::uint64_t triangles;
};

class terrain_mesh_view {
  public:
    explicit terrain_mesh_view(std::span<const terrain_mesh_input> direct) noexcept : direct_(direct) {}

    terrain_mesh_view(std::span<const terrain_canonical_face* const> faces,
                      std::span<const terrain_covered_face> coverage,
                      std::span<const terrain_drawable_row> order) noexcept
        : faces_(faces), coverage_(coverage), order_(order) {}

    [[nodiscard]] std::size_t size() const noexcept { return coverage_.empty() ? direct_.size() : order_.size(); }

    [[nodiscard]] terrain_mesh_input operator[](std::size_t index) const noexcept {
        if (coverage_.empty())
            return direct_[index];
        const auto& row = coverage_[order_[index].ordinal];
        const auto* face = faces_[row.canonical];
        return {face, {face->key, row.partition.material, row.partition.polygon}};
    }

  private:
    std::span<const terrain_mesh_input> direct_;
    std::span<const terrain_canonical_face* const> faces_;
    std::span<const terrain_covered_face> coverage_;
    std::span<const terrain_drawable_row> order_;
};

struct terrain_vertex {
    float3 position;
    float3 normal;
    float blend;
};

struct terrain_triangle_row {
    terrain_face_key face;
    std::uint16_t underlay;
    std::uint16_t overlay;
};

struct terrain_mesh_rows {
    std::pmr::vector<terrain_vertex> vertices;
    std::pmr::vector<std::uint32_t> indices;
    std::pmr::vector<terrain_triangle_row> triangles;
};

[[nodiscard]] std::uint64_t admit_terrain_mesh(const fp::FpScope& scope, terrain_mesh_view inputs,
                                               scene_acquisition_admission::workspace& admission,
                                               std::pmr::memory_resource& memory = *std::pmr::get_default_resource(),
                                               std::span<terrain_drawable_row> counted = {});

/// Counts the native grid and emitted row workspace.
[[nodiscard]] std::uint64_t terrain_mesh_workspace(std::uint64_t triangles) noexcept;

/// Builds an admitted part, preserving partition, fan, grid and winding order.
[[nodiscard]] terrain_mesh_rows build_terrain_mesh(const fp::FpScope& scope, terrain_mesh_view inputs,
                                                   submission_anchor anchor, const terrain_outlines& outlines,
                                                   std::span<const std::optional<terrain_feather_index>> indices,
                                                   std::uint64_t triangles, std::pmr::memory_resource& memory,
                                                   const scene_acquisition_admission::workspace* scene = nullptr,
                                                   terrain_feather_work* feather_budget = nullptr);

[[nodiscard]] std::uint16_t terrain_base_material(paint_coverage paint) noexcept;

} // namespace khaoz::worlddata::map
