#ifndef KHAOZ_PRODUCERS_H
#define KHAOZ_PRODUCERS_H

#include "khaoz_worldstore.h"

#ifdef __cplusplus
extern "C" {
#endif

/* Producers make drawable data from one leased world data version. Every door may run on any thread. */
/* A refusal writes nothing, except that a short buffer writes the counts it needs. */
/* A library without the worlddata domain answers KHAOZ_ERROR_UNSUPPORTED from every door. */

#define KHAOZ_PRODUCERS_SPLAT_CHANNELS 5u
#define KHAOZ_PRODUCERS_BIOMES 6u

/* One vertex in the layout of the managed ModelVertex. */
typedef struct khaoz_producers_model_vertex {
    float position[3];
    float normal[3];
    float color[4];
    float uv[2];
    float tangent[4];
} khaoz_producers_model_vertex;

typedef struct khaoz_producers_splat_weights {
    float grass;
    float dirt;
    float rock;
    float sand;
    float snow;
} khaoz_producers_splat_weights;

typedef struct khaoz_producers_rgb {
    float r;
    float g;
    float b;
} khaoz_producers_rgb;

/* The shares of a biome's grass weight that move to the other channels. */
typedef struct khaoz_producers_splat_bias {
    float dirt;
    float rock;
    float sand;
    float snow;
} khaoz_producers_splat_bias;

typedef struct khaoz_producers_terrain_chunk_desc {
    uint32_t byte_size;
    uint32_t abi_version;
    /* The chunk starts at cell * metres_per_cell in float32 and spans one cell. */
    int32_t cell_x;
    int32_t cell_z;
    float metres_per_cell;
    uint32_t resolution;
    float skirt_depth;
    float snow_line;
    /* Vertex colours of grass, dirt, rock, sand and snow. */
    khaoz_producers_rgb ramp[KHAOZ_PRODUCERS_SPLAT_CHANNELS];
    /* Indexed by biome id. */
    khaoz_producers_splat_bias biome_bias[KHAOZ_PRODUCERS_BIOMES];
} khaoz_producers_terrain_chunk_desc;

typedef struct khaoz_producers_terrain_chunk_buffers {
    khaoz_producers_model_vertex* vertices;
    /* Optional. The same vertices with grass, dirt, rock and sand as their colour. Uses vertex_capacity. */
    khaoz_producers_model_vertex* packed_vertices;
    khaoz_producers_splat_weights* weights;
    /* Optional. The dominant biome of each surface vertex. */
    uint8_t* biomes;
    uint32_t* indices;
    uint32_t vertex_capacity;
    uint32_t biome_capacity;
    uint32_t index_capacity;
    uint32_t vertex_stride;
    uint32_t weight_stride;
    uint32_t reserved0;
} khaoz_producers_terrain_chunk_buffers;

typedef struct khaoz_producers_terrain_chunk_result {
    uint32_t vertex_count;
    uint32_t surface_vertex_count;
    uint32_t index_count;
    uint32_t reserved0;
    float bounds_min[3];
    float bounds_max[3];
} khaoz_producers_terrain_chunk_result;

/* Meshes one streamed terrain chunk: a (resolution + 1) squared surface grid, four skirts, a splat mix per */
/* vertex and the bounds. Positions are chunk local in X and Z. The field must not need managed sampling. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_producers_terrain_chunk(khaoz_worldstore_token lease,
                                                                const khaoz_producers_terrain_chunk_desc* desc,
                                                                const khaoz_producers_terrain_chunk_buffers* buffers,
                                                                khaoz_producers_terrain_chunk_result* result);

#ifdef __cplusplus
}
#endif

#endif
