#pragma once

#include "terrain_feather_index.hpp"

#include <cstdint>
#include <memory_resource>
#include <span>
#include <vector>

namespace khaoz::worlddata::map {

struct terrain_mesh_input {
    const terrain_canonical_face* face;
    terrain_coverage_view partition;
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

[[nodiscard]] std::uint64_t admit_terrain_mesh(const fp::FpScope& scope, std::span<const terrain_mesh_input> inputs,
                                               terrain_admission& admission,
                                               std::pmr::memory_resource& memory = *std::pmr::get_default_resource());
[[nodiscard]] std::uint64_t
count_terrain_triangles(const fp::FpScope& scope, std::span<const terrain_mesh_input> inputs,
                        std::pmr::memory_resource& memory = *std::pmr::get_default_resource());

/// Builds an admitted part, preserving partition, fan, grid and winding order.
[[nodiscard]] terrain_mesh_rows build_terrain_mesh(const fp::FpScope& scope, std::span<const terrain_mesh_input> inputs,
                                                   submission_anchor anchor, const terrain_outlines& outlines,
                                                   std::span<const std::optional<terrain_feather_index>> indices,
                                                   std::uint64_t triangles, std::pmr::memory_resource& memory);

[[nodiscard]] std::uint16_t terrain_base_material(paint_coverage paint) noexcept;

} // namespace khaoz::worlddata::map
