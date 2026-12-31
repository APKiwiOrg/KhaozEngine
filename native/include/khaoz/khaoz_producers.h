#ifndef KHAOZ_PRODUCERS_H
#define KHAOZ_PRODUCERS_H

#include "khaoz_tiles.h"
#include "khaoz_worldstore.h"

#ifdef __cplusplus
extern "C" {
#endif

/* Producers make drawable data. Every door may run on any thread. */
/* A refusal writes only the counts a short buffer needs or a documented diagnostic. */
/* A door that reads a leased world data version or prepared window answers KHAOZ_ERROR_UNSUPPORTED without the */
/* worlddata domain. */
/* No door does work that it throws away. A door with buffers checks them before it starts. A door whose result has a */
/* token calculates once and keeps the rows: they stay readable and unchanged until khaoz_producers_release, also */
/* after the lease of the call has ended. With KHAOZ_OK there is always a token, also for a result without rows. Only */
/* a call that asks and makes no result has none, and neither has a refusal. A pointer without a row is null. */

/* The owner of the rows of one result. */
typedef uint64_t khaoz_producers_token;

/* Ends the rows of a result. Zero and a token that has ended answer KHAOZ_ERROR_STALE_HANDLE, and a token of another */
/* area answers KHAOZ_ERROR_WRONG_KIND. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_producers_release(khaoz_producers_token token);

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

typedef struct khaoz_producers_tile_ground_result {
    khaoz_producers_token token;
    /* The mesh in the order of its triangles. */
    const khaoz_producers_model_vertex* vertices;
    /* The vertices that differ in any byte of vertex and outline normal, in the order of their first use. */
    const khaoz_producers_model_vertex* merged_vertices;
    /* Three floats for each merged vertex. */
    const float* outline_normals;
    /* One index into the merged vertices for each mesh vertex. */
    const uint32_t* indices;
    const khaoz_producers_ground_range* ranges;
    uint32_t vertex_count;
    /* At most vertex_count. */
    uint32_t merged_count;
    uint32_t range_count;
    uint32_t reserved0;
} khaoz_producers_tile_ground_result;

/* Meshes the ground of one region and plane, full or coarse, as KhaozEngine.TileWorld.TileGroundMesher defines */
/* it, and prepares what its upload copies. A region and plane without a drawable tile has no vertex and every */
/* range. The lease holds a tile world whose catalog is the one of the context. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_producers_tile_ground(khaoz_worldstore_token lease,
                                                              const khaoz_producers_tile_ground_desc* desc,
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

typedef struct khaoz_producers_interior_meshes_result {
    /* It also keeps the interiors of the world for khaoz_producers_tile_interiors. */
    khaoz_producers_token token;
    const khaoz_producers_text_range* names;
    const uint16_t* text;
    uint32_t name_count;
    uint32_t text_count;
} khaoz_producers_interior_meshes_result;

/* Builds the interiors of the world and names the mesh keys of its roofs, each once and in the order of their first */
/* roof. A roof without a key names the empty text. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_producers_tile_interiors_meshes(khaoz_worldstore_token lease,
                                                                        const khaoz_tiles_read_context* context,
                                                                        khaoz_producers_interior_meshes_result* result);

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
    /* The window as KhaozEngine.Primitives.InteriorWindow. */
    float window_min_x;
    float window_min_z;
    float cell_metres;
    int32_t cells;
    /* 1 when the caller's runtime fuses the sums of a vector transform. */
    uint32_t fused_transforms;
    /* One mesh for each name of the meshes call, in its order. */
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

typedef struct khaoz_producers_tile_interiors_result {
    khaoz_producers_token token;
    /* Four bytes for each cell, floor code then top code, high byte first, rows along positive Z. */
    const uint8_t* texels;
    const khaoz_producers_interior_issue* issues;
    const uint16_t* text;
    uint32_t texel_bytes;
    uint32_t issue_count;
    uint32_t text_count;
    float base_y;
    float step_y;
    int32_t merged_cells;
    int32_t out_of_range_cells;
    uint32_t reserved0;
} khaoz_producers_tile_interiors_result;

/* Makes the interior height field of a window from the interiors that the meshes call keeps, as */
/* TileWorldInteriors.Collect and InteriorHeightFieldBuilder define it. The token of that call stays with its owner, */
/* so more than one field can be made from it. A room whose ceiling is below its floor or with two equal sides is */
/* left out, and a roof with a triangle that is not finite once placed counts as unreadable. Heights without an */
/* encoding and another number of meshes than names are refused with KHAOZ_ERROR_INVALID_ARGUMENT, and the token of */
/* another producer with KHAOZ_ERROR_WRONG_KIND. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_producers_tile_interiors(khaoz_producers_token interiors,
                                                                 const khaoz_producers_tile_interiors_desc* desc,
                                                                 khaoz_producers_tile_interiors_result* result);

/* Flags of khaoz_producers_ground_cover_desc. */
#define KHAOZ_PRODUCERS_GROUND_COVER_SMOOTH_NORMALS 1u
/* Answers whether the rows can be read. It builds nothing, so its KHAOZ_OK has no token and every field is zero. */
#define KHAOZ_PRODUCERS_GROUND_COVER_CHECK_ONLY 2u

/* One plant. The transform is row major, as the managed Matrix4x4, and the position is in world metres. */
typedef struct khaoz_producers_cover_plant {
    float transform[16];
    float position[3];
    float rank;
    /* Index into the model table. */
    uint32_t model;
    uint32_t reserved0;
} khaoz_producers_cover_plant;

typedef struct khaoz_producers_ground_cover_desc {
    uint32_t byte_size;
    uint32_t abi_version;
    khaoz_tiles_read_context context;
    int32_t rx;
    int32_t rz;
    uint32_t flags;
    uint32_t reserved0;
} khaoz_producers_ground_cover_desc;

typedef struct khaoz_producers_ground_cover_result {
    khaoz_producers_token token;
    const khaoz_producers_cover_plant* plants;
    /* The name of each model. */
    const khaoz_producers_text_range* models;
    const uint16_t* text;
    uint32_t plant_count;
    uint32_t model_count;
    uint32_t text_length;
    uint32_t reserved0;
} khaoz_producers_ground_cover_result;

/* The plants of one region's ground cover, every layer in document order. Inputs that only the managed build */
/* serves answer KHAOZ_ERROR_UNSUPPORTED. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_producers_ground_cover(khaoz_worldstore_token lease,
                                                               const khaoz_producers_ground_cover_desc* desc,
                                                               khaoz_producers_ground_cover_result* result);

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
    KHAOZ_PRODUCERS_FOLIAGE_REASON_WORLD_HEIGHT = 7,
    /* The reasons below come from khaoz_producers_window_plants alone. */
    KHAOZ_PRODUCERS_FOLIAGE_REASON_MODEL_MISSING = 8,
    KHAOZ_PRODUCERS_FOLIAGE_REASON_MESH_INDEX = 9,
    KHAOZ_PRODUCERS_FOLIAGE_REASON_MESH_ABSENT = 10
};

typedef struct khaoz_producers_foliage_refusal {
    uint32_t reason;
    uint32_t instance;
} khaoz_producers_foliage_refusal;

/* One patch per square cell, mesh and shadow policy, by rank with equal ranks in input order, packed for drawing. */
/* A refused instance writes only the refusal. Both capacities have to be at least instance_count, which a short */
/* buffer gets as both counts before the layout starts. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_producers_foliage_patches(const khaoz_producers_foliage_desc* desc,
                                                                  const khaoz_producers_foliage_buffers* buffers,
                                                                  khaoz_producers_foliage_result* result,
                                                                  khaoz_producers_foliage_refusal* refusal);

/* One binding per model number in the prepared window. A row whose binding has no parts is refused. */
typedef struct khaoz_producers_window_plant_model {
    /* Mesh table indices in the model's part order. */
    const uint32_t* parts;
    /* Interactor bend scale, maximum lean, wind scale and shiver. */
    float motion[4];
    uint32_t part_count;
    uint32_t casts_shadows;
} khaoz_producers_window_plant_model;

typedef struct khaoz_producers_window_plants_desc {
    uint32_t byte_size;
    uint32_t abi_version;
    uint32_t chunk;
    float patch_size;
    uint32_t model_count;
    uint32_t model_stride;
    uint32_t mesh_count;
    uint32_t mesh_stride;
    const khaoz_producers_window_plant_model* models;
    const khaoz_producers_foliage_mesh* meshes;
} khaoz_producers_window_plants_desc;

typedef struct khaoz_producers_window_plant_refusal {
    /* A khaoz_producers_foliage_reason and a zero-based row and part. */
    uint32_t reason;
    uint32_t row;
    /* UINT32_MAX when the model itself is missing or has no parts. */
    uint32_t part;
} khaoz_producers_window_plant_refusal;

typedef struct khaoz_producers_window_plants_result {
    khaoz_producers_token token;
    const khaoz_producers_foliage_packed* packed;
    const khaoz_producers_foliage_patch* patches;
    int64_t anchor[3]; /* X, Y, Z in metres. */
    uint32_t instance_count;
    uint32_t patch_count;
    khaoz_producers_window_plant_refusal refusal;
    uint32_t reserved0;
} khaoz_producers_window_plants_result;

/* Packs one plant chunk relative to its anchor. Cells use the absolute roots. No plant is left out: a mesh that is */
/* absent refuses its row, which khaoz_producers_foliage_patches does not. The result owns its rows even after the */
/* window ends. KHAOZ_ERROR_STALE_HANDLE is an ended window or a dropped chunk, KHAOZ_ERROR_WRONG_KIND another token. */
/* KHAOZ_ERROR_INVALID_ARGUMENT is a bad descriptor, a chunk past the end or a refused row, and only a refused row */
/* writes result.refusal. Clear it before the call to tell them apart. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_producers_window_plants(uint64_t window,
                                                                const khaoz_producers_window_plants_desc* desc,
                                                                khaoz_producers_window_plants_result* result);

/* Merged props read no world data. */

/* One copy of a source mesh: scaled, turned about positive Y and moved, in that order. */
typedef struct khaoz_producers_prop_placement {
    float position[3];
    float scale;
    /* In radians. */
    float yaw;
    /* Index into the source meshes. */
    uint32_t mesh;
} khaoz_producers_prop_placement;

/* Borrowed for the call. A mesh without a vertex leaves its placements out, so it also stands for an unknown one. */
typedef struct khaoz_producers_prop_mesh {
    const khaoz_producers_model_vertex* vertices;
    const uint32_t* indices;
    uint32_t vertex_count;
    uint32_t index_count;
} khaoz_producers_prop_mesh;

typedef struct khaoz_producers_prop_cluster_desc {
    uint32_t byte_size;
    uint32_t abi_version;
    const khaoz_producers_prop_placement* placements;
    const khaoz_producers_prop_mesh* meshes;
    uint32_t placement_count;
    uint32_t mesh_count;
    uint32_t placement_stride;
    uint32_t mesh_stride;
    /* The stride of the source vertices. */
    uint32_t vertex_stride;
    /* The side in metres of the cubes whose vertices become one, or zero to keep every vertex. */
    float cell;
} khaoz_producers_prop_cluster_desc;

/* Set when the first component of normal, colour, texture coordinate and tangent is finite in every vertex. */
#define KHAOZ_PRODUCERS_PROP_CLUSTER_FINITE 1u

typedef struct khaoz_producers_prop_cluster_result {
    khaoz_producers_token token;
    const khaoz_producers_model_vertex* vertices;
    /* Three floats for each vertex. */
    const float* outline_normals;
    /* Indices of index_bytes bytes each. */
    const void* indices;
    uint32_t vertex_count;
    uint32_t index_count;
    /* Two bytes, or four when an index is above 65,535. */
    uint32_t index_bytes;
    uint32_t flags;
    /* Corners that named a vertex their source mesh does not have. */
    uint64_t dropped_corners;
    /* All zero without a vertex. */
    float bounds_min[3];
    float bounds_max[3];
} khaoz_producers_prop_cluster_result;

/* Merges the placed props of one cluster into one mesh in world space, thins it when a cell is given and prepares */
/* what its upload copies. Vertices and triangles keep their order, and cells take the order of their first vertex. */
/* More than 2,147,483,647 merged vertices or indices are refused with KHAOZ_ERROR_OUT_OF_MEMORY. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_producers_prop_cluster(const khaoz_producers_prop_cluster_desc* desc,
                                                               khaoz_producers_prop_cluster_result* result);

#ifdef __cplusplus
}
#endif

#endif
