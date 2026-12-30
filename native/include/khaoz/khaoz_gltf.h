#ifndef KHAOZ_GLTF_H
#define KHAOZ_GLTF_H

#include "khaoz_animation.h"
#include "khaoz_core.h"

#ifdef __cplusplus
extern "C" {
#endif

#define KHAOZ_GLTF_DESCRIPTOR_VERSION 1u
#define KHAOZ_GLTF_NONE 0xffffffffu

#define KHAOZ_GLTF_MAX_FILE_BYTES 268435456u
#define KHAOZ_GLTF_MAX_EXTERNAL_BYTES 536870912u

/* A document token is valid until release. Zero is never valid. */
typedef uint64_t khaoz_gltf_token;

enum khaoz_gltf_open_flags { KHAOZ_GLTF_OPEN_FILES = 1, KHAOZ_GLTF_OPEN_LOAD_IF_LOCAL = 2 };

enum khaoz_gltf_kind {
    KHAOZ_GLTF_SCENE = 1,
    KHAOZ_GLTF_GROUPS = 2,
    KHAOZ_GLTF_RIGID_PARTS = 4,
    KHAOZ_GLTF_SKINNED_FLAT = 8,
    KHAOZ_GLTF_SKINNED_PARTS = 16,
    KHAOZ_GLTF_PART_INDICES = 32,
    KHAOZ_GLTF_SKELETON = 64,
    KHAOZ_GLTF_CLIPS = 128,
    KHAOZ_GLTF_NAMED_NODES = 256,
    KHAOZ_GLTF_COVERAGE = 512
};

enum khaoz_gltf_reason {
    KHAOZ_GLTF_REASON_NONE = 0,
    KHAOZ_GLTF_REASON_FILE_TOO_LARGE = 1,
    KHAOZ_GLTF_REASON_JSON_TOO_LARGE = 2,
    KHAOZ_GLTF_REASON_BUFFERS_TOO_LARGE = 3,
    KHAOZ_GLTF_REASON_JSON_TOO_DEEP = 4,
    KHAOZ_GLTF_REASON_TABLE_TOO_LONG = 5,
    KHAOZ_GLTF_REASON_TOO_MANY_PRIMITIVES = 6,
    KHAOZ_GLTF_REASON_TOO_MANY_ATTRIBUTES = 7,
    KHAOZ_GLTF_REASON_NODE_TOO_DEEP = 8,
    KHAOZ_GLTF_REASON_ACCESSOR_TOO_LONG = 9,
    KHAOZ_GLTF_REASON_DECODED_BYTES_OVER_BUDGET = 10,
    KHAOZ_GLTF_REASON_VISITS_OVER_BUDGET = 11,
    KHAOZ_GLTF_REASON_SPARSE_OVER_ACCESSOR = 12,
    KHAOZ_GLTF_REASON_STRING_TOO_LONG = 13,
    KHAOZ_GLTF_REASON_ARITHMETIC_OVERFLOW = 14,
    KHAOZ_GLTF_REASON_NUMBER_OVER_32_BITS = 15,
    KHAOZ_GLTF_REASON_RANGE_OUTSIDE_BYTES = 16,
    KHAOZ_GLTF_REASON_GLB_HEADER_TRUNCATED = 17,
    KHAOZ_GLTF_REASON_GLB_BAD_MAGIC = 18,
    KHAOZ_GLTF_REASON_GLB_BAD_VERSION = 19,
    KHAOZ_GLTF_REASON_GLB_LENGTH_PAST_FILE = 20,
    KHAOZ_GLTF_REASON_GLB_BYTES_AFTER_LENGTH = 21,
    KHAOZ_GLTF_REASON_GLB_CHUNK_HEAD_TRUNCATED = 22,
    KHAOZ_GLTF_REASON_GLB_CHUNK_EMPTY = 23,
    KHAOZ_GLTF_REASON_GLB_CHUNK_UNPADDED = 24,
    KHAOZ_GLTF_REASON_GLB_CHUNK_PAST_LENGTH = 25,
    KHAOZ_GLTF_REASON_GLB_JSON_NOT_FIRST = 26,
    KHAOZ_GLTF_REASON_GLB_CHUNK_REPEATED = 27,
    KHAOZ_GLTF_REASON_GLB_BINARY_NOT_SECOND = 28,
    KHAOZ_GLTF_REASON_INDEX_OUT_OF_RANGE = 29,
    KHAOZ_GLTF_REASON_VIEW_EMPTY = 30,
    KHAOZ_GLTF_REASON_VIEW_PAST_BUFFER = 31,
    KHAOZ_GLTF_REASON_VIEW_STRIDE_INVALID = 32,
    KHAOZ_GLTF_REASON_VIEW_STRIDE_OVER_LENGTH = 33,
    KHAOZ_GLTF_REASON_ACCESSOR_EMPTY = 34,
    KHAOZ_GLTF_REASON_ACCESSOR_NORMALIZED_TYPE = 35,
    KHAOZ_GLTF_REASON_ACCESSOR_OFFSET_WITHOUT_VIEW = 36,
    KHAOZ_GLTF_REASON_ACCESSOR_BOUNDS_SIZE = 37,
    KHAOZ_GLTF_REASON_ACCESSOR_STRIDE_BELOW_ELEMENT = 38,
    KHAOZ_GLTF_REASON_INDEX_VIEW_FORMAT = 39,
    KHAOZ_GLTF_REASON_VERTEX_ELEMENT_UNALIGNED = 40,
    KHAOZ_GLTF_REASON_ACCESSOR_UNALIGNED = 41,
    KHAOZ_GLTF_REASON_ACCESSOR_PAST_VIEW = 42,
    KHAOZ_GLTF_REASON_ACCESSOR_VALUE_OUTSIDE_BOUNDS = 43,
    KHAOZ_GLTF_REASON_SPARSE_EMPTY = 44,
    KHAOZ_GLTF_REASON_SPARSE_INDEX_TYPE = 45,
    KHAOZ_GLTF_REASON_SPARSE_VIEW_STRIDED = 46,
    KHAOZ_GLTF_REASON_SPARSE_INDEX_OUT_OF_RANGE = 47,
    KHAOZ_GLTF_REASON_PRIMITIVE_MODE_UNKNOWN = 48,
    KHAOZ_GLTF_REASON_ATTRIBUTE_COUNT_MISMATCH = 49,
    KHAOZ_GLTF_REASON_ATTRIBUTE_FORMAT = 50,
    KHAOZ_GLTF_REASON_ATTRIBUTE_OVERLAP = 51,
    KHAOZ_GLTF_REASON_POSITION_NOT_FINITE = 52,
    KHAOZ_GLTF_REASON_NORMAL_NOT_UNIT = 53,
    KHAOZ_GLTF_REASON_TANGENT_SIGN = 54,
    KHAOZ_GLTF_REASON_TANGENT_NOT_UNIT = 55,
    KHAOZ_GLTF_REASON_JOINT_INVALID = 56,
    KHAOZ_GLTF_REASON_JOINT_OUT_OF_RANGE = 57,
    KHAOZ_GLTF_REASON_WEIGHT_SET_MISSING = 58,
    KHAOZ_GLTF_REASON_WEIGHT_SETS_DIFFER = 59,
    KHAOZ_GLTF_REASON_WEIGHT_SUM = 60,
    KHAOZ_GLTF_REASON_INDEX_FORMAT = 61,
    KHAOZ_GLTF_REASON_INDEX_SPARSE = 62,
    KHAOZ_GLTF_REASON_INDEX_VIEW_TARGET = 63,
    KHAOZ_GLTF_REASON_INDEX_VIEW_STRIDED = 64,
    KHAOZ_GLTF_REASON_INDEX_COUNT_FOR_MODE = 65,
    KHAOZ_GLTF_REASON_INDEX_PAST_VERTICES = 66,
    KHAOZ_GLTF_REASON_INDEX_PAST_VERTICES_UNDRAWN = 67,
    KHAOZ_GLTF_REASON_INDEX_RESTART_VALUE = 68,
    KHAOZ_GLTF_REASON_NODE_TWO_PARENTS = 69,
    KHAOZ_GLTF_REASON_NODE_CYCLE = 70,
    KHAOZ_GLTF_REASON_SCENE_ROOT_HAS_PARENT = 71,
    KHAOZ_GLTF_REASON_NODE_MATRIX_WITH_PARTS = 72,
    KHAOZ_GLTF_REASON_NODE_MATRIX_NOT_AFFINE = 73,
    KHAOZ_GLTF_REASON_NODE_MATRIX_NOT_INVERTIBLE = 74,
    KHAOZ_GLTF_REASON_NODE_MATRIX_NOT_DECOMPOSABLE = 75,
    KHAOZ_GLTF_REASON_NODE_TRANSLATION_NOT_FINITE = 76,
    KHAOZ_GLTF_REASON_NODE_ROTATION_NOT_UNIT = 77,
    KHAOZ_GLTF_REASON_NODE_SCALE_NOT_FINITE = 78,
    KHAOZ_GLTF_REASON_MORPH_WEIGHTS_WITHOUT_MESH = 79,
    KHAOZ_GLTF_REASON_SKIN_WITHOUT_MESH = 80,
    KHAOZ_GLTF_REASON_SKINNED_MESH_WITHOUT_JOINTS = 81,
    KHAOZ_GLTF_REASON_SKIN_WITHOUT_JOINTS = 82,
    KHAOZ_GLTF_REASON_SKIN_JOINTS_IN_TWO_TREES = 83,
    KHAOZ_GLTF_REASON_INVERSE_BINDS_COUNT = 84,
    KHAOZ_GLTF_REASON_INVERSE_BINDS_FORMAT = 85,
    KHAOZ_GLTF_REASON_INVERSE_BINDS_VIEW_TARGET = 86,
    KHAOZ_GLTF_REASON_INVERSE_BIND_MATRIX = 87,
    KHAOZ_GLTF_REASON_ANIMATION_INPUT_FORMAT = 88,
    KHAOZ_GLTF_REASON_ANIMATION_OUTPUT_FORMAT = 89,
    KHAOZ_GLTF_REASON_ANIMATION_OUTPUT_COUNT = 90,
    KHAOZ_GLTF_REASON_ANIMATION_VIEW = 91,
    KHAOZ_GLTF_REASON_JSON_INVALID = 92,
    KHAOZ_GLTF_REASON_JSON_INVALID_TEXT = 93,
    KHAOZ_GLTF_REASON_JSON_DUPLICATE_MEMBER = 94,
    KHAOZ_GLTF_REASON_JSON_WRONG_TYPE = 95,
    KHAOZ_GLTF_REASON_JSON_NOT_AN_INTEGER = 96,
    KHAOZ_GLTF_REASON_JSON_NUMBER_NOT_FINITE = 97,
    KHAOZ_GLTF_REASON_JSON_ARRAY_LENGTH = 98,
    KHAOZ_GLTF_REASON_JSON_UNKNOWN_VALUE = 99,
    KHAOZ_GLTF_REASON_ASSET_VERSION_UNSUPPORTED = 100,
    KHAOZ_GLTF_REASON_REQUIRED_EXTENSION_UNKNOWN = 101,
    KHAOZ_GLTF_REASON_EXTENSION_NOT_LISTED = 102,
    KHAOZ_GLTF_REASON_MESH_MORPH_TARGETS_DIFFER = 103,
    KHAOZ_GLTF_REASON_MESH_MORPH_WEIGHTS_COUNT = 104,
    KHAOZ_GLTF_REASON_BUFFER_WITHOUT_DATA = 105,
    KHAOZ_GLTF_REASON_BUFFER_EMPTY = 106,
    KHAOZ_GLTF_REASON_BUFFER_TOO_SHORT = 107,
    KHAOZ_GLTF_REASON_DATA_URI_UNSUPPORTED = 108,
    KHAOZ_GLTF_REASON_DATA_URI_INVALID_BASE64 = 109,
    KHAOZ_GLTF_REASON_EXTERNAL_WITHOUT_FILES = 110,
    KHAOZ_GLTF_REASON_EXTERNAL_PATH_ROOTED = 111,
    KHAOZ_GLTF_REASON_EXTERNAL_PATH_CHARACTER = 112,
    KHAOZ_GLTF_REASON_EXTERNAL_PATH_NAMES_NO_FILE = 113,
    KHAOZ_GLTF_REASON_EXTERNAL_FILES_TOO_LARGE = 114,
    KHAOZ_GLTF_REASON_EXTERNAL_PATH_DEVICE_NAME = 115,
    KHAOZ_GLTF_REASON_EXTERNAL_PATH_PART_ENDING = 116,
    KHAOZ_GLTF_REASON_MATERIAL_VALUE_OUT_OF_RANGE = 117,
    KHAOZ_GLTF_REASON_IMAGE_VIEW_TARGET = 118,
    KHAOZ_GLTF_REASON_PRIMITIVE_ATTRIBUTES_EMPTY = 119,
    KHAOZ_GLTF_REASON_MORPH_TARGET_EMPTY = 120,
    KHAOZ_GLTF_REASON_CORNERS_OVER_BUDGET = 121,
    KHAOZ_GLTF_REASON_INVALID_WORLD_TRANSFORM = 122,
    KHAOZ_GLTF_REASON_NO_TRIANGLES = 123,
    KHAOZ_GLTF_REASON_WELD_PROBES_OVER_BUDGET = 124,
    KHAOZ_GLTF_REASON_VERTICES_OVER_BUDGET = 125,
    KHAOZ_GLTF_REASON_KEYS_OVER_BUDGET = 126,
    KHAOZ_GLTF_REASON_NO_SKINNED_MESH = 127,
    KHAOZ_GLTF_REASON_SKIN_JOINT_LIMIT = 128,
    KHAOZ_GLTF_REASON_SKIN_JOINT_INDEX = 129,
    KHAOZ_GLTF_REASON_ANIMATION_SPARSE_ROTATION = 130,
    KHAOZ_GLTF_REASON_INCOMPATIBLE_SKIN = 131,
    KHAOZ_GLTF_REASON_ACCESSOR_VALUE_NOT_FINITE = 132,
    KHAOZ_GLTF_REASON_ARGUMENT = 256,
    KHAOZ_GLTF_REASON_DESCRIPTOR_SIZE = 257,
    KHAOZ_GLTF_REASON_DESCRIPTOR_VERSION = 258,
    KHAOZ_GLTF_REASON_NOT_LOADED = 259,
    KHAOZ_GLTF_REASON_ALREADY_LOADED = 260,
    KHAOZ_GLTF_REASON_NOT_BUILT = 261,
    KHAOZ_GLTF_REASON_STALE_TOKEN = 262,
    KHAOZ_GLTF_REASON_BUSY = 263,
    KHAOZ_GLTF_REASON_CAPACITY = 264,
    KHAOZ_GLTF_REASON_HOST_ALLOCATION = 265
};

enum khaoz_gltf_table {
    KHAOZ_GLTF_TABLE_FILE = 0,
    KHAOZ_GLTF_TABLE_JSON = 1,
    KHAOZ_GLTF_TABLE_BUFFERS = 2,
    KHAOZ_GLTF_TABLE_BUFFER_VIEWS = 3,
    KHAOZ_GLTF_TABLE_ACCESSORS = 4,
    KHAOZ_GLTF_TABLE_IMAGES = 5,
    KHAOZ_GLTF_TABLE_TEXTURES = 6,
    KHAOZ_GLTF_TABLE_SAMPLERS = 7,
    KHAOZ_GLTF_TABLE_MATERIALS = 8,
    KHAOZ_GLTF_TABLE_MESHES = 9,
    KHAOZ_GLTF_TABLE_PRIMITIVES = 10,
    KHAOZ_GLTF_TABLE_NODES = 11,
    KHAOZ_GLTF_TABLE_SKINS = 12,
    KHAOZ_GLTF_TABLE_ANIMATIONS = 13,
    KHAOZ_GLTF_TABLE_SCENES = 14,
    KHAOZ_GLTF_TABLE_CAMERAS = 15,
    KHAOZ_GLTF_TABLE_ANIMATION_SAMPLERS = 16,
    KHAOZ_GLTF_TABLE_NONE = -1
};

typedef struct khaoz_gltf_refusal {
    uint32_t reason;
    uint32_t table;
    uint32_t index;
    uint32_t reserved;
    uint64_t found;
    uint64_t bound;
    /* Part, vertex and joint indices for SKIN_JOINT_INDEX. */
    uint32_t part;
    uint32_t vertex;
    float joints[4];
} khaoz_gltf_refusal;

typedef struct khaoz_gltf_file {
    const uint8_t* bytes;
    uint64_t length;
} khaoz_gltf_file;

typedef struct khaoz_gltf_open_desc {
    uint32_t size;
    uint32_t version;
    khaoz_gltf_file file;
    uint32_t flags;
    uint32_t reserved;
} khaoz_gltf_open_desc;

/* A count of elements starting at first in the indicated array. Text is UTF-8 without a terminator. */
typedef struct khaoz_gltf_range {
    uint32_t first;
    uint32_t count;
} khaoz_gltf_range;

typedef struct khaoz_gltf_request {
    khaoz_gltf_range path;
    khaoz_gltf_range uri;
    uint32_t levels_up;
    uint32_t table;
    uint32_t index;
} khaoz_gltf_request;

typedef struct khaoz_gltf_request_counts {
    uint32_t requests;
    uint32_t text_bytes;
} khaoz_gltf_request_counts;

enum khaoz_gltf_image_origin {
    KHAOZ_GLTF_IMAGE_ORIGIN_NONE = 0,
    KHAOZ_GLTF_IMAGE_ORIGIN_BINARY_CHUNK = 1,
    KHAOZ_GLTF_IMAGE_ORIGIN_VIEW = 2,
    KHAOZ_GLTF_IMAGE_ORIGIN_DATA_URI = 3,
    KHAOZ_GLTF_IMAGE_ORIGIN_EXTERNAL = 4
};

enum khaoz_gltf_image_source {
    KHAOZ_GLTF_IMAGE_SOURCE_NONE = 0,
    KHAOZ_GLTF_IMAGE_SOURCE_MODEL = 1,
    KHAOZ_GLTF_IMAGE_SOURCE_EXTERNAL = 2,
    KHAOZ_GLTF_IMAGE_SOURCE_OWNED = 3
};

typedef struct khaoz_gltf_image {
    uint32_t origin;
    uint32_t source;
    /* Index in the request list for an external source, otherwise KHAOZ_GLTF_NONE. */
    uint32_t file;
    uint32_t reserved;
    uint64_t offset;
    uint64_t length;
    /* Base address only for an owned source. It is valid until release. */
    const uint8_t* owned;
    const uint8_t* uri;
    uint32_t uri_length;
} khaoz_gltf_image;

enum khaoz_gltf_material_channels {
    KHAOZ_GLTF_MATERIAL_BASE_COLOR = 1,
    KHAOZ_GLTF_MATERIAL_NORMAL = 2,
    KHAOZ_GLTF_MATERIAL_METALLIC_ROUGHNESS = 4,
    KHAOZ_GLTF_MATERIAL_EMISSIVE = 8
};

typedef struct khaoz_gltf_material {
    uint32_t base_color;
    uint32_t normal;
    uint32_t metallic_roughness;
    uint32_t emissive;
    float alpha_cutoff;
    float emissive_factor[3];
    float base_color_factor[4];
    uint32_t has_pbr;
    /* The channel names a texture, including when its selected image is unavailable. */
    uint32_t textured;
} khaoz_gltf_material;

typedef struct khaoz_gltf_surface_counts {
    uint32_t images;
    uint32_t materials;
    uint32_t single_material;
} khaoz_gltf_surface_counts;

typedef struct khaoz_gltf_vec3 {
    float values[3];
} khaoz_gltf_vec3;

typedef struct khaoz_gltf_vec4 {
    float values[4];
} khaoz_gltf_vec4;

typedef struct khaoz_gltf_matrix {
    float values[16];
} khaoz_gltf_matrix;

/* The vertex layouts of MeshVertex and SkinnedVertex. */
typedef struct khaoz_gltf_vertex {
    float position[3];
    float normal[3];
    float color[4];
    float uv[2];
    float tangent[4];
} khaoz_gltf_vertex;

typedef struct khaoz_gltf_skinned_vertex {
    float position[3];
    float normal[3];
    float color[4];
    float uv[2];
    float joints[4];
    float weights[4];
    float tangent[4];
} khaoz_gltf_skinned_vertex;

typedef struct khaoz_gltf_build_desc {
    uint32_t size;
    uint32_t version;
    uint32_t kinds;
    uint32_t fused;
    uint32_t sse_inverse;
    uint32_t base_color_count;
    /* No entries, or one color factor per material. Borrowed for this call only. */
    const khaoz_gltf_vec4* base_colors;
} khaoz_gltf_build_desc;

typedef struct khaoz_gltf_part {
    uint32_t kind;
    uint32_t material;
    /* Vertices in the table for kind. Indices are local to the part. */
    khaoz_gltf_range vertices;
    khaoz_gltf_range indices;
} khaoz_gltf_part;

typedef struct khaoz_gltf_rig {
    uint32_t kind;
    /* parents and joint_to_node name nodes relative to this rig. */
    khaoz_gltf_range nodes;
    khaoz_gltf_range joint_to_node;
    /* A common range in inverse_binds and rest_worlds. Empty for SKELETON. */
    khaoz_gltf_range matrices;
} khaoz_gltf_rig;

typedef struct khaoz_gltf_clip {
    khaoz_gltf_range name;
    float duration;
    /* Track nodes name logical glTF indices. Channel offsets are local to the clip. */
    khaoz_gltf_range tracks;
    khaoz_gltf_range times;
    khaoz_gltf_range vectors;
    khaoz_gltf_range quaternions;
} khaoz_gltf_clip;

typedef struct khaoz_gltf_named_node {
    khaoz_gltf_range name;
    khaoz_gltf_matrix world;
} khaoz_gltf_named_node;

typedef struct khaoz_gltf_coverage_use {
    uint32_t mesh;
    uint32_t primitive;
    int32_t node;
    /* Part ordinal within the kind named by the coverage row. */
    uint32_t part;
    /* first_element and first_triangle are local to the part. Elements are rigid indices or skinned vertices. */
    uint32_t first_element;
    uint32_t element_count;
    uint32_t first_triangle;
    uint32_t triangle_count;
} khaoz_gltf_coverage_use;

typedef struct khaoz_gltf_coverage_occurrence {
    uint32_t mesh;
    int32_t node;
    khaoz_gltf_matrix world;
} khaoz_gltf_coverage_occurrence;

typedef struct khaoz_gltf_coverage_influence {
    khaoz_gltf_vec4 joints;
    khaoz_gltf_vec4 weights;
} khaoz_gltf_coverage_influence;

typedef struct khaoz_gltf_coverage_material {
    uint32_t material;
    uint32_t opaque;
} khaoz_gltf_coverage_material;

typedef struct khaoz_gltf_coverage {
    uint32_t kind;
    khaoz_gltf_range uses;
    /* Starting at the relevant range's first, consume element_count entries per use in use order. */
    khaoz_gltf_range rigid_corner_indices;
    khaoz_gltf_range skin_influences;
    khaoz_gltf_range occurrences;
    khaoz_gltf_range materials;
} khaoz_gltf_coverage;

typedef struct khaoz_gltf_counts {
    uint32_t vertices;
    uint32_t skinned_vertices;
    uint32_t indices;
    uint32_t parts;
    uint32_t rigs;
    uint32_t parents;
    uint32_t rest_poses;
    uint32_t logical_nodes;
    uint32_t joint_to_node;
    uint32_t node_names;
    uint32_t inverse_binds;
    uint32_t rest_worlds;
    uint32_t clips;
    uint32_t tracks;
    uint32_t times;
    uint32_t vectors;
    uint32_t quaternions;
    uint32_t named_nodes;
    uint32_t coverage;
    uint32_t coverage_uses;
    uint32_t rigid_corner_indices;
    uint32_t skin_influences;
    uint32_t coverage_occurrences;
    uint32_t coverage_materials;
    uint32_t text_bytes;
} khaoz_gltf_counts;

typedef struct khaoz_gltf_buffers {
    uint32_t size;
    uint32_t version;
    khaoz_gltf_counts capacity;
    khaoz_gltf_vertex* vertices;
    khaoz_gltf_skinned_vertex* skinned_vertices;
    uint32_t* indices;
    khaoz_gltf_part* parts;
    khaoz_gltf_rig* rigs;
    int32_t* parents;
    khaoz_animation_pose* rest_poses;
    uint32_t* logical_nodes;
    uint32_t* joint_to_node;
    khaoz_gltf_range* node_names;
    khaoz_gltf_matrix* inverse_binds;
    khaoz_gltf_matrix* rest_worlds;
    khaoz_gltf_clip* clips;
    khaoz_animation_track* tracks;
    float* times;
    khaoz_gltf_vec3* vectors;
    khaoz_gltf_vec4* quaternions;
    khaoz_gltf_named_node* named_nodes;
    khaoz_gltf_coverage* coverage;
    khaoz_gltf_coverage_use* coverage_uses;
    uint32_t* rigid_corner_indices;
    khaoz_gltf_coverage_influence* skin_influences;
    khaoz_gltf_coverage_occurrence* coverage_occurrences;
    khaoz_gltf_coverage_material* coverage_materials;
    uint8_t* text_bytes;
} khaoz_gltf_buffers;

/* Model and external buffers stay valid and unchanged from open or successful load to release. */
/* Never pass a mapped file or storage that can be returned to a pool. */
/* Buffers have the declared extent and alignment. Writable ranges must not overlap arguments or borrowed storage. */
/* Refusal is optional. One call at a time per token, including release. BUSY uses KHAOZ_ERROR_FAULTED. */
/* A refused open writes zero to a valid token output. LOAD_IF_LOCAL loads a document with no requests. */
/* FILES accepts GLB or UTF-8 JSON. Without FILES the model must be GLB. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gltf_open(const khaoz_gltf_open_desc* desc, khaoz_gltf_token* doc,
                                                  khaoz_gltf_refusal* refusal);

/* Requests visit buffers by index, then images by index. */
/* The first reference to each normalized path keeps its URI, table and index. */
/* The normalized path names the external file. The URI is its original spelling in the model. */
/* Counts are returned even on INSUFFICIENT_CAPACITY. No row or text is written on failure. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gltf_requests(khaoz_gltf_token doc, khaoz_gltf_request* rows, uint32_t capacity,
                                                      uint8_t* text, uint32_t text_capacity,
                                                      khaoz_gltf_request_counts* counts, khaoz_gltf_refusal* refusal);

/* Pass one buffer per request in request order. A loaded document refuses load with ALREADY_LOADED. */
/* A refused load keeps the document and its requests available for retry with corrected buffers. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gltf_load(khaoz_gltf_token doc, const khaoz_gltf_file* files, uint32_t count,
                                                  khaoz_gltf_refusal* refusal);

/* After load. Counts are returned even on INSUFFICIENT_CAPACITY. No row is written on failure. */
/* Image URI points at the stated external URI, if any, and is valid until release. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gltf_surfaces(khaoz_gltf_token doc, khaoz_gltf_image* images,
                                                      uint32_t image_capacity, khaoz_gltf_material* materials,
                                                      uint32_t material_capacity, khaoz_gltf_surface_counts* counts,
                                                      khaoz_gltf_refusal* refusal);

/* Build requires a loaded document, even when there are no requests. Success replaces the previous result. */
/* COVERAGE applies to explicitly requested part kinds. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gltf_build(khaoz_gltf_token doc, const khaoz_gltf_build_desc* desc,
                                                   khaoz_gltf_counts* counts, khaoz_gltf_refusal* refusal);

/* Copy the last successful build. No array is written if any buffer is invalid or too short. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gltf_read(khaoz_gltf_token doc, const khaoz_gltf_buffers* buffers,
                                                  khaoz_gltf_refusal* refusal);
/* A BUSY release keeps the token live. Keep the borrowed buffers valid until release succeeds. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gltf_release(khaoz_gltf_token doc, khaoz_gltf_refusal* refusal);

#ifdef __cplusplus
}
#endif

#endif
