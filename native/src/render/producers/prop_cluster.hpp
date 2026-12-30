#pragma once

#include "common/fp_scope.hpp"
#include "khaoz/khaoz_producers.h"
#include "model_vertex.hpp"

#include <cstdint>
#include <span>
#include <vector>

namespace khaoz::render::producers {

/// Placements and the meshes they name. Every mesh index is inside the table. A cell of zero keeps every vertex.
struct prop_cluster_input {
    std::span<const khaoz_producers_prop_placement> placements;
    std::span<const khaoz_producers_prop_mesh> meshes;
    float cell;
};

/// Totals over the placements whose mesh has a vertex, which cannot wrap because both factors have 32 bits.
struct prop_cluster_totals {
    std::uint64_t vertices;
    std::uint64_t indices;
};

struct prop_cluster_mesh {
    std::vector<model_vertex> vertices;
    std::vector<std::uint32_t> indices;
    std::uint64_t dropped_corners = 0;
};

struct mesh_facts {
    xyz min;
    xyz max;
    bool finite;
};

[[nodiscard]] prop_cluster_totals count_props(const prop_cluster_input& input) noexcept;

/// Merges and thins as KhaozEngine.Terrain.PropHlod does, with sums that never fuse.
[[nodiscard]] prop_cluster_mesh merge_props(const fp::FpScope& scope, const prop_cluster_input& input,
                                            const prop_cluster_totals& totals);

/// What publishing the mesh asks of its vertices, as MeshBounds and CoverageUploadEvidence read them.
[[nodiscard]] mesh_facts facts_of(std::span<const model_vertex> vertices) noexcept;

} // namespace khaoz::render::producers
