#pragma once

#include "common/matrix_inverse.hpp"
#include "document.hpp"
#include "refusal.hpp"
#include "tables.hpp"

#include <optional>
#include <string>
#include <vector>

namespace khaoz::render::gltf {

inline constexpr matrix_values identity_matrix{1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1};

struct named_node {
    std::string name;
    matrix_values world;
};

struct node_world {
    matrix_values matrix{};
    std::optional<refusal> failure;

    [[nodiscard]] const matrix_values& get() const;
};

[[nodiscard]] matrix_values local_matrix(const node_row& node, bool fused) noexcept;
[[nodiscard]] std::vector<node_world> world_matrices(const fp::FpScope& scope, const loaded_document& document,
                                                     fp::runtime_math math);
[[nodiscard]] std::vector<named_node> load_named_nodes(const loaded_document& document, fp::runtime_math math);

} // namespace khaoz::render::gltf
