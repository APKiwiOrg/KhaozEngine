#pragma once

#include "common/matrix_inverse.hpp"
#include "document.hpp"
#include "matrix_checks.hpp"
#include "tables.hpp"
#include "work.hpp"

#include <cstdint>
#include <string>
#include <vector>

namespace khaoz::render::gltf {

struct skeleton {
    std::vector<std::int32_t> parents;
    std::vector<joint_pose> rest_local;
    std::vector<std::uint32_t> logical_nodes;
    std::vector<std::string> names;
    std::vector<std::uint32_t> joint_to_node;
};

struct skin_rig {
    std::vector<matrix_values> inverse_binds;
    std::vector<matrix_values> rest_world;
    skeleton hierarchy;
};

[[nodiscard]] skeleton load_attachment_skeleton(const loaded_document& document, fp::runtime_math math,
                                                work_count& work);
[[nodiscard]] skin_rig load_skin_rig(const fp::FpScope& scope, const loaded_document& document, skin_index skin,
                                     fp::runtime_math math, work_count& work);

} // namespace khaoz::render::gltf
