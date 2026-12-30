#pragma once

#include "common/fp_scope.hpp"
#include "khaoz/khaoz_producers.h"
#include "khaoz/worlddata/terrain_read.hpp"

#include <cstdint>
#include <optional>

namespace khaoz::render::producers {

struct terrain_chunk_shape {
    uint32_t surface_vertices;
    uint32_t vertices;
    uint32_t indices;
};

/// The counts of one chunk, or nothing for resolution 0 and for counts that a managed array cannot hold.
std::optional<terrain_chunk_shape> shape_of_terrain_chunk(uint32_t resolution) noexcept;

/// Fills buffers that already hold the counts of the shape. The samples are those of the desc's chunk.
void mesh_terrain_chunk(const fp::FpScope& scope, const khaoz_producers_terrain_chunk_desc& desc,
                        const worlddata::terrain::chunk_sample_grid& samples, float water_level,
                        const khaoz_producers_terrain_chunk_buffers& buffers,
                        khaoz_producers_terrain_chunk_result& result) noexcept;

} // namespace khaoz::render::producers
