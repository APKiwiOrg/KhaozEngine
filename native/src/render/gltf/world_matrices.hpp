#pragma once

#include "common/matrix_inverse.hpp"
#include "document.hpp"
#include "tables.hpp"

#include <string>
#include <vector>

namespace khaoz::render::gltf {

inline constexpr matrix_values identity_matrix{1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1};

struct named_node {
    std::string name;
    matrix_values world;
};

[[nodiscard]] std::vector<matrix_values> world_matrices(const fp::FpScope& scope, const loaded_document& document,
                                                        fp::runtime_math math);
[[nodiscard]] std::vector<named_node> load_named_nodes(const loaded_document& document, fp::runtime_math math);

} // namespace khaoz::render::gltf
