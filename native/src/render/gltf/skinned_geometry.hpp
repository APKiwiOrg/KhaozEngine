#pragma once

#include "common/matrix_inverse.hpp"
#include "coverage_source.hpp"
#include "document.hpp"
#include "geometry_vertex.hpp"
#include "render/frame_math.hpp"
#include "skeleton.hpp"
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

struct skinned_mesh {
    skinned_part geometry;
    skin_rig rig;
};

struct skinned_parts {
    std::vector<skinned_part> parts;
    skin_rig rig;
};

[[nodiscard]] skinned_mesh load_skinned(const loaded_document& document, fp::runtime_math math, work_count& work,
                                        std::span<const frame_vec4> base_colors = {});
[[nodiscard]] skinned_parts load_skinned_part_geometry(const loaded_document& document, fp::runtime_math math,
                                                       work_count& work, std::span<const frame_vec4> base_colors = {},
                                                       coverage_source* source = nullptr);
[[nodiscard]] std::vector<std::vector<std::uint32_t>> load_skinned_part_indices(const loaded_document& document,
                                                                                work_count& work);

} // namespace khaoz::render::gltf
