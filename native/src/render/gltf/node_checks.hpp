#pragma once

#include "tables.hpp"

#include <cstdint>
#include <span>
#include <vector>

// The node forest and what its nodes state.
namespace khaoz::render::gltf {

struct node_forest {
    std::vector<std::uint32_t> root;  // of each node
    std::vector<std::int32_t> parent; // -1 at a root
    std::vector<std::uint16_t> depth;
};

// Refuses a node with two parents, a cycle and a tree deeper than its limit. Walks with a list, never by recursion.
[[nodiscard]] node_forest check_node_graph(std::span<const node_row> nodes);

// A node that a scene lists is a root of the forest.
void check_scene_roots(std::span<const scene_row> scenes, const node_forest& forest);

// Transforms, and that a skin stands with a mesh whose primitives all have joints.
void check_node_content(std::span<const node_row> nodes, std::span<const mesh_row> meshes);

} // namespace khaoz::render::gltf
