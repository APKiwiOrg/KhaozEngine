#pragma once

#include "document.hpp"
#include "geometry_vertex.hpp"
#include "render/frame_math.hpp"
#include "tables.hpp"
#include "work.hpp"

#include <cstdint>
#include <optional>
#include <span>
#include <vector>

namespace khaoz::render::gltf {

struct skinned_vertex {
    frame_vec3 position;
    frame_vec3 normal;
    frame_vec4 color;
    mesh_uv uv;
    frame_vec4 joints;
    frame_vec4 weights;
    frame_vec4 tangent;
};

static_assert(sizeof(skinned_vertex) == 96);

struct skinned_part {
    std::optional<material_index> material;
    std::vector<skinned_vertex> vertices;
    std::vector<std::uint32_t> indices;
};

[[nodiscard]] skinned_part load_skinned(const loaded_document& document, work_count& work,
                                        std::span<const frame_vec4> base_colors = {});
[[nodiscard]] std::vector<skinned_part> load_skinned_part_geometry(const loaded_document& document, work_count& work,
                                                                   std::span<const frame_vec4> base_colors = {});
[[nodiscard]] std::vector<std::vector<std::uint32_t>> load_skinned_part_indices(const loaded_document& document,
                                                                                work_count& work);

} // namespace khaoz::render::gltf
