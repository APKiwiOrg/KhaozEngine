#pragma once

#include "common/fp_scope.hpp"
#include "khaoz/khaoz_core.h"
#include "tile_ground_vertex.hpp"

#include <cstdint>
#include <span>
#include <vector>

namespace khaoz::render::producers {

/// What the ground upload copies: the vertices that differ in any byte of vertex and outline normal, in the order of
/// their first use, and one index per source vertex.
struct ground_streams {
    std::vector<ground_mesh_vertex> vertices;
    std::vector<xyz> outline_normals;
    std::vector<std::uint32_t> indices;
};

/// Outline normals as the model upload builds them, then the merge of ExactGroundMeshReuse.
[[nodiscard]] khaoz_status prepare_ground_streams(const fp::FpScope& scope, std::span<const ground_mesh_vertex> source,
                                                  ground_streams& into);

} // namespace khaoz::render::producers
