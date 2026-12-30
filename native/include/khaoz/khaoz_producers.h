#ifndef KHAOZ_PRODUCERS_H
#define KHAOZ_PRODUCERS_H

#include "khaoz_tiles.h"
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

/* Flags of khaoz_producers_tile_ground_desc. */
#define KHAOZ_PRODUCERS_TILE_GROUND_COARSE 1u
#define KHAOZ_PRODUCERS_TILE_GROUND_SMOOTH_NORMALS 2u

/* The flag of a full detail ground range, one per tile. */
#define KHAOZ_PRODUCERS_RANGE_DRAWN 1u
/* Flags of a coarse range, one per cell of four by four tiles. The sides that take every tile edge point. */
#define KHAOZ_PRODUCERS_RANGE_SOUTH 1u
#define KHAOZ_PRODUCERS_RANGE_EAST 2u
#define KHAOZ_PRODUCERS_RANGE_NORTH 4u
#define KHAOZ_PRODUCERS_RANGE_WEST 8u
/* Set on a cell that is drawn as one. A split cell marks its drawn tiles from TILE_SHIFT on, row by row. */
#define KHAOZ_PRODUCERS_RANGE_COMPATIBLE 16u
#define KHAOZ_PRODUCERS_RANGE_TILE_SHIFT 16u

/* The slot of one ground material in the material set that the mesh is drawn with. */
typedef struct khaoz_producers_material_slot {
    uint16_t material;
    uint16_t reserved0;
    int32_t slot;
} khaoz_producers_material_slot;

/* The vertices of one tile or coarse cell. Every triangle has its own three, so vertex ordinals are indices. */
typedef struct khaoz_producers_ground_range {
    uint32_t first;
    uint32_t count;
    uint32_t flags;
} khaoz_producers_ground_range;

typedef struct khaoz_producers_tile_ground_desc {
    uint32_t byte_size;
    uint32_t abi_version;
    khaoz_tiles_read_context context;
    int32_t rx;
    int32_t rz;
    int32_t plane;
    uint32_t flags;
    /* From 0 up to but not including 1. */
    float jitter_amplitude;
    /* The feather width of a material that states none. Positive and finite. */
    float feather_width_metres;
    /* Sorted by material without a repeat. It has to hold every material that the mesh asks for. */
    const khaoz_producers_material_slot* slots;
    uint32_t slot_count;
    uint32_t reserved0;
} khaoz_producers_tile_ground_desc;

typedef struct khaoz_producers_tile_ground_buffers {
    /* The mesh in the order of its triangles. */
    khaoz_producers_model_vertex* vertices;
    /* The vertices that differ in any byte of vertex and outline normal, in the order of their first use. */
    khaoz_producers_model_vertex* merged_vertices;
    /* Three floats for each merged vertex. */
    float* outline_normals;
    /* One index into the merged vertices for each mesh vertex. */
    uint32_t* indices;
    khaoz_producers_ground_range* ranges;
    /* The capacity of each of the first four. */
    uint32_t vertex_capacity;
    uint32_t range_capacity;
    uint32_t vertex_stride;
    uint32_t range_stride;
} khaoz_producers_tile_ground_buffers;

typedef struct khaoz_producers_tile_ground_result {
    uint32_t vertex_count;
    /* At most vertex_count. Zero after a short buffer, which ends the call before the merge. */
    uint32_t merged_count;
    uint32_t range_count;
    uint32_t reserved0;
} khaoz_producers_tile_ground_result;

/* Meshes the ground of one region and plane, full or coarse, as KhaozEngine.TileWorld.TileGroundMesher defines */
/* it, and prepares what its upload copies. A region and plane without a drawable tile has no vertex and every */
/* range. The lease holds a tile world whose catalog is the one of the context. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_producers_tile_ground(khaoz_worldstore_token lease,
                                                              const khaoz_producers_tile_ground_desc* desc,
                                                              const khaoz_producers_tile_ground_buffers* buffers,
                                                              khaoz_producers_tile_ground_result* result);

/* A range of UTF-16 code units in the text of the same call. */
typedef struct khaoz_producers_text_range {
    uint32_t offset;
    uint32_t count;
} khaoz_producers_text_range;

/* Flag of khaoz_producers_interiors_state. The world needs the managed collector, so it has no interiors here. */
#define KHAOZ_PRODUCERS_INTERIORS_MANAGED_ONLY 1u

typedef struct khaoz_producers_interiors_state {
    /* It changes with every edit and every region that loads or unloads. Zero with the flag above. */
    uint64_t generation;
    uint32_t flags;
    uint32_t reserved0;
} khaoz_producers_interiors_state;

/* Which interiors the leased version has, without building them. The lease holds a tile world whose catalog is the */
/* one of the context. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_producers_tile_interiors_generation(khaoz_worldstore_token lease,
                                                                            const khaoz_tiles_read_context* context,
                                                                            khaoz_producers_interiors_state* state);

typedef struct khaoz_producers_interior_meshes_buffers {
    khaoz_producers_text_range* names;
    uint16_t* text;
    uint32_t name_capacity;
    uint32_t text_capacity;
} khaoz_producers_interior_meshes_buffers;

typedef struct khaoz_producers_interior_meshes_result {
    uint32_t name_count;
    uint32_t text_count;
} khaoz_producers_interior_meshes_result;

/* The mesh keys that the roofs of the world name, each once and in the order of their first roof. A roof without a */
/* key names the empty text. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_producers_tile_interiors_meshes(
    khaoz_worldstore_token lease, const khaoz_tiles_read_context* context,
    const khaoz_producers_interior_meshes_buffers* buffers, khaoz_producers_interior_meshes_result* result);

/* The geometry of one name, as ranges of the positions and indices of the call. No index means that the host could */
/* not read the mesh. Indices count from the first position of their own mesh. */
typedef struct khaoz_producers_interior_mesh {
    uint32_t first_position;
    uint32_t position_count;
    uint32_t first_index;
    uint32_t index_count;
} khaoz_producers_interior_mesh;

typedef struct khaoz_producers_tile_interiors_desc {
    uint32_t byte_size;
    uint32_t abi_version;
    khaoz_tiles_read_context context;
    /* The window as KhaozEngine.Primitives.InteriorWindow. */
    float window_min_x;
    float window_min_z;
    float cell_metres;
    int32_t cells;
    /* 1 when the caller's runtime fuses the sums of a vector transform. */
    uint32_t fused_transforms;
    /* One mesh for each name of the meshes call on the same lease, in its order. */
    uint32_t mesh_count;
    const khaoz_producers_interior_mesh* meshes;
    /* Three floats for each position. */
    const float* positions;
    const int32_t* indices;
    uint32_t position_count;
    uint32_t index_count;
} khaoz_producers_tile_interiors_desc;

/* Kinds of khaoz_producers_interior_issue. */
#define KHAOZ_PRODUCERS_INTERIOR_DIAGONAL_WALL 1u
#define KHAOZ_PRODUCERS_INTERIOR_WALL_INNER_EDGE 2u
#define KHAOZ_PRODUCERS_INTERIOR_ROOF_MESH 3u
#define KHAOZ_PRODUCERS_INTERIOR_STEP 4u
#define KHAOZ_PRODUCERS_INTERIOR_ROOM_LEFT_OUT 5u

/* Reasons of an unreadable roof. */
#define KHAOZ_PRODUCERS_ROOF_NOT_GIVEN 1u
#define KHAOZ_PRODUCERS_ROOF_REFUSED 2u
#define KHAOZ_PRODUCERS_ROOF_PITCH 3u
#define KHAOZ_PRODUCERS_ROOF_TOO_MANY_SAMPLES 4u
#define KHAOZ_PRODUCERS_ROOF_NOT_FINITE 5u

/* Reasons of a room that is left out. */
#define KHAOZ_PRODUCERS_ROOM_CEILING_BELOW_FLOOR 1u
#define KHAOZ_PRODUCERS_ROOM_FLAT 2u

/* What the host logs. A wall or roof row has its object, anchor tile and archetype key, a roof row also its mesh */
/* name. A step row has the source height bounds. A room row has its tiles and planes. Other fields are zero. */
typedef struct khaoz_producers_interior_issue {
    uint32_t kind;
    uint32_t reason;
    int64_t object_id;
    int32_t x;
    int32_t z;
    int32_t plane;
    int32_t width;
    int32_t height;
    int32_t top_plane;
    khaoz_producers_text_range archetype;
    uint32_t mesh;
    float lowest;
    float highest;
    uint32_t reserved0;
} khaoz_producers_interior_issue;

typedef struct khaoz_producers_tile_interiors_buffers {
    /* Four bytes for each cell, floor code then top code, high byte first, rows along positive Z. */
    uint8_t* texels;
    khaoz_producers_interior_issue* issues;
    uint16_t* text;
    uint32_t texel_capacity;
    uint32_t issue_capacity;
    uint32_t text_capacity;
    uint32_t issue_stride;
} khaoz_producers_tile_interiors_buffers;

typedef struct khaoz_producers_tile_interiors_result {
    float base_y;
    float step_y;
    int32_t merged_cells;
    int32_t out_of_range_cells;
    uint32_t issue_count;
    uint32_t text_count;
} khaoz_producers_tile_interiors_result;

/* Makes the interior height field of a window from the rows of the whole world, as TileWorldInteriors.Collect and */
/* InteriorHeightFieldBuilder define it. A room whose ceiling is below its floor or with two equal sides is left out, */
/* and a roof with a triangle that is not finite once placed counts as unreadable. Heights without an encoding are */
/* refused with KHAOZ_ERROR_INVALID_ARGUMENT. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_producers_tile_interiors(khaoz_worldstore_token lease,
                                                                 const khaoz_producers_tile_interiors_desc* desc,
                                                                 const khaoz_producers_tile_interiors_buffers* buffers,
                                                                 khaoz_producers_tile_interiors_result* result);

#ifdef __cplusplus
}
#endif

#endif
