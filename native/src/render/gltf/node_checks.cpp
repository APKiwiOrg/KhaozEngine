#include "node_checks.hpp"

#include "limits.hpp"
#include "matrix_checks.hpp"

#include <algorithm>
#include <cmath>
#include <utility>

namespace khaoz::render::gltf {
namespace {

constexpr float unit_rotation_tolerance = 0.00769F;

template <std::size_t Size> bool finite(const std::array<float, Size>& values) noexcept {
    return std::all_of(values.begin(), values.end(), [](float value) { return std::isfinite(value); });
}

// Summed in pairs, as the vector length of .NET.
bool unit_rotation(const std::array<float, 4>& q) noexcept {
    const float length = std::sqrt((q[0] * q[0] + q[1] * q[1]) + (q[2] * q[2] + q[3] * q[3]));
    return finite(q) && std::fabs(length - 1) <= unit_rotation_tolerance;
}

void check_transform(const node_row& node, subject at) {
    if (node.matrix) {
        if (node.translation || node.rotation || node.scale)
            refuse(refusal_reason::node_matrix_with_parts, at);
        if (!affine(*node.matrix))
            refuse(refusal_reason::node_matrix_not_affine, at);
        if (!invertible(*node.matrix))
            refuse(refusal_reason::node_matrix_not_invertible, at);
        if (!decomposable(*node.matrix))
            refuse(refusal_reason::node_matrix_not_decomposable, at);
    }
    if (node.translation && !finite(*node.translation))
        refuse(refusal_reason::node_translation_not_finite, at);
    if (node.rotation && !unit_rotation(*node.rotation))
        refuse(refusal_reason::node_rotation_not_unit, at);
    if (node.scale && !finite(*node.scale))
        refuse(refusal_reason::node_scale_not_finite, at);
}

bool has_joints(const primitive_row& primitive) noexcept {
    return std::any_of(primitive.attributes.begin(), primitive.attributes.end(), [](const attribute_row& attribute) {
        return attribute.semantic == attribute_semantic::joints_0;
    });
}

} // namespace

node_forest check_node_graph(std::span<const node_row> nodes) {
    const auto count = static_cast<std::uint32_t>(nodes.size());
    node_forest forest{std::vector<std::uint32_t>(count), std::vector<std::int32_t>(count, -1),
                       std::vector<std::uint16_t>(count)};
    for (std::uint32_t node = 0; node < count; ++node) {
        for (const node_index child : nodes[node].children) {
            if (forest.parent[child.get()] >= 0)
                refuse(refusal_reason::node_two_parents, {gltf_table::nodes, child.get()}, node);
            forest.parent[child.get()] = static_cast<std::int32_t>(node);
        }
    }
    std::vector<bool> seen(count, false);
    std::vector<std::pair<std::uint32_t, std::uint32_t>> open; // node and its depth
    for (std::uint32_t root = 0; root < count; ++root) {
        if (forest.parent[root] >= 0)
            continue;
        open.emplace_back(root, 1U);
        while (!open.empty()) {
            const auto [node, depth] = open.back();
            open.pop_back();
            require_within(limits::node_depth, depth, {gltf_table::nodes, node});
            seen[node] = true;
            forest.root[node] = root;
            forest.depth[node] = static_cast<std::uint16_t>(depth - 1);
            for (const node_index child : nodes[node].children)
                open.emplace_back(child.get(), depth + 1);
        }
    }
    // With one parent each, a node that no root reaches is in a cycle or below one.
    const auto unreached = std::find(seen.begin(), seen.end(), false);
    if (unreached != seen.end())
        refuse(refusal_reason::node_cycle, {gltf_table::nodes, static_cast<std::uint32_t>(unreached - seen.begin())});
    return forest;
}

void check_scene_roots(std::span<const scene_row> scenes, const node_forest& forest) {
    for (std::uint32_t scene = 0; scene < scenes.size(); ++scene) {
        for (const node_index node : scenes[scene].roots) {
            if (forest.parent[node.get()] >= 0)
                refuse(refusal_reason::scene_root_has_parent, {gltf_table::scenes, scene}, node.get());
        }
    }
}

void check_node_content(std::span<const node_row> nodes, std::span<const mesh_row> meshes) {
    // A mesh is asked for joints once, however many skinned nodes show it.
    std::vector<std::optional<bool>> skinnable(meshes.size());
    for (std::uint32_t index = 0; index < nodes.size(); ++index) {
        const node_row& node = nodes[index];
        const subject at{gltf_table::nodes, index};
        check_transform(node, at);
        if (!node.weights.empty() && !node.mesh)
            refuse(refusal_reason::morph_weights_without_mesh, at, node.weights.size());
        if (!node.skin)
            continue;
        if (!node.mesh)
            refuse(refusal_reason::skin_without_mesh, at, node.skin->get());
        std::optional<bool>& joints = skinnable[node.mesh->get()];
        if (!joints) {
            const auto& primitives = meshes[node.mesh->get()].primitives;
            joints = std::all_of(primitives.begin(), primitives.end(), has_joints);
        }
        if (!*joints)
            refuse(refusal_reason::skinned_mesh_without_joints, at, node.mesh->get());
    }
}

} // namespace khaoz::render::gltf
