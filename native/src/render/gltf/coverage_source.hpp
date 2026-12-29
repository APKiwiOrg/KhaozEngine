#pragma once

#include "render/frame_math.hpp"
#include "tables.hpp"

#include <cstdint>
#include <optional>
#include <vector>

namespace khaoz::render::gltf {

struct coverage_use {
    std::uint32_t mesh;
    std::uint32_t primitive;
    std::int32_t node;
    std::uint32_t part;
    std::uint32_t first_element;
    std::uint32_t element_count;
    std::uint32_t first_triangle;
    std::uint32_t triangle_count;
};

struct coverage_occurrence {
    std::uint32_t mesh;
    std::int32_t node;
    matrix_values world;
};

struct coverage_influence {
    frame_vec4 joints;
    frame_vec4 weights;
};

struct coverage_material {
    std::optional<material_index> material;
    bool opaque;
};

struct coverage_source {
    std::vector<coverage_use> uses;
    std::vector<std::uint32_t> rigid_corner_indices;
    std::vector<coverage_influence> skin_influences;
    std::vector<coverage_occurrence> occurrences;
    std::vector<coverage_material> materials;
};

[[nodiscard]] inline coverage_material source_material(const document_tables& tables,
                                                       std::optional<material_index> material) noexcept {
    return {material, !material || tables.materials[material->get()].alpha == alpha_mode::opaque};
}

} // namespace khaoz::render::gltf
