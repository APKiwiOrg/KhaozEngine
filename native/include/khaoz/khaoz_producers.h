#ifndef KHAOZ_PRODUCERS_H
#define KHAOZ_PRODUCERS_H

#include "khaoz_worldstore.h"

#ifdef __cplusplus
extern "C" {
#endif

/* Producers make drawable data. Every door may run on any thread. */
/* A refusal writes nothing, except that a short buffer writes the counts it needs. */
/* A door that reads a leased world data version answers KHAOZ_ERROR_UNSUPPORTED in a library without the */
/* worlddata domain. */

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

/* Foliage layout reads no world data, so every library with the render domain answers it. */

/* A mesh that is absent has its instances left out, and one that foliage cannot draw refuses the call. */
enum khaoz_producers_foliage_mesh_state {
    KHAOZ_PRODUCERS_FOLIAGE_MESH_PRESENT = 0,
    KHAOZ_PRODUCERS_FOLIAGE_MESH_ABSENT = 1,
    KHAOZ_PRODUCERS_FOLIAGE_MESH_UNUSABLE = 2
};

typedef struct khaoz_producers_foliage_mesh {
    /* The preparation order of the mesh. Patches of one cell are sorted by it, then by index and generation. */
    int64_t order;
    int32_t index;
    int32_t generation;
    float bounds_min[3];
    float bounds_max[3];
    float alpha_cutoff;
    uint32_t state;
} khaoz_producers_foliage_mesh;

typedef struct khaoz_producers_foliage_instance {
    /* Row major, as the managed Matrix4x4. */
    float transform[16];
    /* Interactor bend scale, maximum lean, wind scale and shiver. */
    float motion[4];
    float rank;
    /* Index into the mesh table. */
    uint32_t mesh;
    uint32_t casts_shadows;
    uint32_t reserved0;
} khaoz_producers_foliage_instance;

/* One instance in the layout of the foliage vertex stream. */
typedef struct khaoz_producers_foliage_packed {
    float model[16];
    /* Rank, local root Y, inverse local height and alpha cutoff. */
    float parameters[4];
    float motion[4];
} khaoz_producers_foliage_packed;

enum khaoz_producers_foliage_patch_flags {
    KHAOZ_PRODUCERS_FOLIAGE_PATCH_CASTS_SHADOWS = 1,
    KHAOZ_PRODUCERS_FOLIAGE_PATCH_CUSTOM_MOTION = 2
};

/* One rank sorted run of one mesh in one cell. */
typedef struct khaoz_producers_foliage_patch {
    uint32_t mesh;
    uint32_t first_instance;
    uint32_t instance_count;
    uint32_t flags;
    float bounds_min[3];
    float bounds_max[3];
    float root_min[2];
    float root_max[2];
    float max_height;
    float lean_height;
    float shiver_height;
    float wind_scale_height;
} khaoz_producers_foliage_patch;

typedef struct khaoz_producers_foliage_desc {
    uint32_t byte_size;
    uint32_t abi_version;
    /* The origin that the transforms are relative to, or zero. Cells are cut in absolute metres. */
    double anchor_x;
    double anchor_z;
    float patch_size;
    uint32_t instance_count;
    uint32_t instance_stride;
    uint32_t mesh_count;
    uint32_t mesh_stride;
    uint32_t reserved0;
    const khaoz_producers_foliage_instance* instances;
    const khaoz_producers_foliage_mesh* meshes;
    /* Optional. The absolute X and Z of every instance, which then choose its cell instead of the anchor. */
    const float* roots;
} khaoz_producers_foliage_desc;

typedef struct khaoz_producers_foliage_buffers {
    khaoz_producers_foliage_packed* packed;
    /* The input index of every packed instance. */
    uint32_t* input_order;
    khaoz_producers_foliage_patch* patches;
    uint32_t instance_capacity;
    uint32_t patch_capacity;
    uint32_t instance_stride;
    uint32_t patch_stride;
} khaoz_producers_foliage_buffers;

typedef struct khaoz_producers_foliage_result {
    uint32_t instance_count;
    uint32_t patch_count;
} khaoz_producers_foliage_result;

/* Why an instance refuses the call. The first instance in input order that fails names the reason. */
enum khaoz_producers_foliage_reason {
    KHAOZ_PRODUCERS_FOLIAGE_REASON_NONE = 0,
    KHAOZ_PRODUCERS_FOLIAGE_REASON_RANK = 1,
    KHAOZ_PRODUCERS_FOLIAGE_REASON_NOT_AFFINE = 2,
    KHAOZ_PRODUCERS_FOLIAGE_REASON_SINGULAR = 3,
    KHAOZ_PRODUCERS_FOLIAGE_REASON_MESH_UNUSABLE = 4,
    KHAOZ_PRODUCERS_FOLIAGE_REASON_MESH_BOUNDS = 5,
    KHAOZ_PRODUCERS_FOLIAGE_REASON_WORLD_BOUNDS = 6,
    KHAOZ_PRODUCERS_FOLIAGE_REASON_WORLD_HEIGHT = 7
};

typedef struct khaoz_producers_foliage_refusal {
    uint32_t reason;
    uint32_t instance;
} khaoz_producers_foliage_refusal;

/* One patch per square cell, mesh and shadow policy, by rank with equal ranks in input order, packed for drawing. */
/* A refused instance writes only the refusal. Buffers of instance_count entries always suffice. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_producers_foliage_patches(const khaoz_producers_foliage_desc* desc,
                                                                  const khaoz_producers_foliage_buffers* buffers,
                                                                  khaoz_producers_foliage_result* result,
                                                                  khaoz_producers_foliage_refusal* refusal);

#ifdef __cplusplus
}
#endif

#endif
