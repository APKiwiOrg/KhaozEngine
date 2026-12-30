#pragma once

#include "common/matrix_inverse.hpp"
#include "coverage_source.hpp"
#include "document.hpp"
#include "render/frame_math.hpp"
#include "tables.hpp"
#include "weld_mesh.hpp"
#include "work.hpp"

#include <optional>
#include <span>
#include <vector>

namespace khaoz::render::gltf {

struct material_part {
    std::optional<material_index> material;
    rigid_mesh mesh;
};

[[nodiscard]] rigid_mesh load_geometry(const loaded_document& document, fp::runtime_math math, work_count& work,
                                       std::span<const frame_vec4> base_colors = {},
                                       std::optional<uint32_t> planned_corners = {});
[[nodiscard]] std::vector<rigid_mesh> load_groups(const loaded_document& document, fp::runtime_math math,
                                                  work_count& work, std::span<const frame_vec4> base_colors = {},
                                                  std::optional<uint32_t> planned_corners = {});
[[nodiscard]] std::vector<material_part> load_material_parts(const loaded_document& document, fp::runtime_math math,
                                                             work_count& work,
                                                             std::span<const frame_vec4> base_colors = {},
                                                             coverage_source* source = nullptr,
                                                             std::optional<uint32_t> planned_corners = {});

} // namespace khaoz::render::gltf
