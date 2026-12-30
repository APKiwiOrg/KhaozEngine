#include "abi/abi_guard.hpp"
#include "abi/abi_version.hpp"
#include "common/fp_scope.hpp"
#include "khaoz/khaoz_producers.h"
#include "producer_lease.hpp"
#include "terrain_chunk.hpp"

#include <memory>

namespace {

namespace terrain = khaoz::worlddata::terrain;
using khaoz::render::producers::terrain_chunk_shape;

bool valid_buffers(const khaoz_producers_terrain_chunk_buffers& buffers) noexcept {
    return buffers.vertex_stride == sizeof(khaoz_producers_model_vertex) &&
           buffers.weight_stride == sizeof(khaoz_producers_splat_weights) && buffers.reserved0 == 0 &&
           (buffers.vertex_capacity == 0 || (buffers.vertices && buffers.weights)) &&
           (buffers.index_capacity == 0 || buffers.indices) && (buffers.biome_capacity == 0 || buffers.biomes);
}

bool holds(const khaoz_producers_terrain_chunk_buffers& buffers, const terrain_chunk_shape& shape) noexcept {
    return buffers.vertex_capacity >= shape.vertices && buffers.index_capacity >= shape.indices &&
           (!buffers.biomes || buffers.biome_capacity >= shape.surface_vertices);
}

const char* reason_of(terrain::chunk_sample_refusal_reason reason) noexcept {
    switch (reason) {
    case terrain::chunk_sample_refusal_reason::InvalidScale:
        return "Terrain chunk: invalid scale";
    case terrain::chunk_sample_refusal_reason::InvalidResolution:
        return "Terrain chunk: invalid resolution";
    case terrain::chunk_sample_refusal_reason::MissingConfig:
        return "Terrain chunk: the version has no terrain configuration";
    case terrain::chunk_sample_refusal_reason::ReentrantRead:
        return "Terrain chunk: re-entrant read";
    case terrain::chunk_sample_refusal_reason::RequiresManagedSampling:
        return "Terrain chunk: the field requires managed sampling";
    case terrain::chunk_sample_refusal_reason::None:
        break;
    }
    return "Terrain chunk: the samples could not be read";
}

} // namespace

khaoz_status KHAOZ_CALL khaoz_producers_terrain_chunk(khaoz_worldstore_token lease,
                                                      const khaoz_producers_terrain_chunk_desc* desc,
                                                      const khaoz_producers_terrain_chunk_buffers* buffers,
                                                      khaoz_producers_terrain_chunk_result* result) {
    using namespace khaoz::render::producers;
    if (!desc || !buffers || !result || desc->byte_size != sizeof(*desc))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (desc->abi_version != khaoz::current_abi_version())
        return KHAOZ_ERROR_UNSUPPORTED;

    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const auto settings = *desc;
        const auto targets = *buffers;
        const auto shape = shape_of_terrain_chunk(settings.resolution);
        if (!shape || !valid_buffers(targets))
            return KHAOZ_ERROR_INVALID_ARGUMENT;

        khaoz::worlddata::version_lease version;
        if (const auto status = take_lease(lease, version); status != KHAOZ_OK)
            return status;
        const khaoz_producers_terrain_chunk_result counts{
            shape->vertices, shape->surface_vertices, shape->indices, 0, {}, {}};
        if (!holds(targets, *shape)) {
            *result = counts;
            return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
        }

        // The cache lives for this call, so no sample outlives the mesh that was made from it.
        terrain::chunk_sample_cache cache(settings.metres_per_cell);
        std::shared_ptr<const terrain::chunk_sample_grid> samples;
        terrain::chunk_sample_refusal refusal{};
        const terrain::chunk_grid_request request{settings.cell_x, settings.cell_z, settings.metres_per_cell,
                                                  settings.resolution};
        if (const auto status = terrain::read_chunk_samples(cache, version, request, samples, refusal);
            status != KHAOZ_OK) {
            if (refusal.reason != terrain::chunk_sample_refusal_reason::None)
                khaoz::abi::set_last_error(reason_of(refusal.reason));
            return status;
        }
        const float water_level = terrain::sample_water_level(*version);

        // Nothing below can fail, so a refusal above has written nothing.
        *result = counts;
        mesh_terrain_chunk(scope, settings, *samples, water_level, targets, *result);
        return KHAOZ_OK;
    });
}
