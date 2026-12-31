#ifndef KHAOZ_TILES_H
#define KHAOZ_TILES_H

#include "khaoz_worldstore.h"

#ifdef __cplusplus
extern "C" {
#endif

typedef struct khaoz_tiles_byte_view {
    uint32_t byte_size;
    uint32_t abi_version;
    const uint8_t* bytes;
    uint32_t count;
    uint32_t reserved;
} khaoz_tiles_byte_view;

typedef struct khaoz_tiles_digest256 {
    uint8_t bytes[32];
} khaoz_tiles_digest256;

enum khaoz_tiles_refusal_family {
    KHAOZ_TILES_FAMILY_WORLD = 1,
    KHAOZ_TILES_FAMILY_FOLIAGE = 2,
    KHAOZ_TILES_FAMILY_CLEARANCE = 3,
    KHAOZ_TILES_FAMILY_ADMISSION = 4,
    KHAOZ_TILES_FAMILY_INPUT_CONTRACT = 5,
    KHAOZ_TILES_FAMILY_WRITE = 6
};

enum khaoz_tiles_scalar_presence {
    KHAOZ_TILES_HAS_REGION = 1,
    KHAOZ_TILES_HAS_PLANE = 2,
    KHAOZ_TILES_HAS_OBJECT_ID = 4
};

typedef struct khaoz_tiles_refusal {
    uint8_t present;
    uint8_t family;
    uint8_t has_reason;
    uint8_t reserved;
    uint32_t reason;
    uint64_t scalar_presence;
    int32_t rx;
    int32_t rz;
    int32_t plane;
    uint32_t reserved2;
    int64_t object_id;
    khaoz_worldstore_token detail;
} khaoz_tiles_refusal;

/* A reason value of zero is present when has_reason is one. */
enum khaoz_tiles_refusal_reason {
    KHAOZ_TILES_REASON_REGION_MISSING = 0,
    KHAOZ_TILES_REASON_REGION_NOT_LOADED = 1,
    KHAOZ_TILES_REASON_REGION_DIRTY = 2,
    KHAOZ_TILES_REASON_MANIFEST_REGION_DUPLICATE = 3,
    KHAOZ_TILES_REASON_MANIFEST_REGION_HASH_MISSING = 4,
    KHAOZ_TILES_REASON_REGION_HASH_MISMATCH = 5,
    KHAOZ_TILES_REASON_REGION_PLANE_COUNT_MISMATCH = 6,
    KHAOZ_TILES_REASON_REGION_OBJECT_OUTSIDE_BOUNDS = 7,
    KHAOZ_TILES_REASON_REGION_OBJECT_PLANE_OUTSIDE_RANGE = 8,
    KHAOZ_TILES_REASON_REGION_MARKER_OUTSIDE_BOUNDS = 9,
    KHAOZ_TILES_REASON_REGION_MARKER_PLANE_OUTSIDE_RANGE = 10,
    KHAOZ_TILES_REASON_REGION_COORDINATE_MISMATCH = 11,
    KHAOZ_TILES_REASON_REGION_FILE_EMPTY = 12,
    KHAOZ_TILES_REASON_REGION_JSON_MALFORMED = 13,
    KHAOZ_TILES_REASON_OBJECT_MISSING = 14,
    KHAOZ_TILES_REASON_OBJECT_ID_DUPLICATE = 15,
    KHAOZ_TILES_REASON_OBJECT_INDEX_STALE = 16,
    KHAOZ_TILES_REASON_MARKER_MISSING = 17,
    KHAOZ_TILES_REASON_MARKER_NAME_IN_UNLOADED_REGION = 18,
    KHAOZ_TILES_REASON_LAYER_BASE64_MALFORMED = 19,
    KHAOZ_TILES_REASON_LAYER_BYTE_COUNT_MISMATCH = 20,
    KHAOZ_TILES_REASON_SCHEMA_RESOURCE_MISSING = 21,
    KHAOZ_TILES_REASON_WORLD_VALIDATION_FAILED = 22,
    KHAOZ_TILES_REASON_WORLD_STALE_REGION_DELETE_FAILED = 23,
    KHAOZ_TILES_REASON_MANIFEST_READ_FAILED = 24,
    KHAOZ_TILES_REASON_MANIFEST_NOT_OBJECT = 25,
    KHAOZ_TILES_REASON_MANIFEST_JSON_MALFORMED = 26,
    KHAOZ_TILES_REASON_MANIFEST_FORMAT_VERSION_MISSING = 27,
    KHAOZ_TILES_REASON_MANIFEST_FORMAT_VERSION_NOT_INTEGER = 28,
    KHAOZ_TILES_REASON_MANIFEST_FORMAT_VERSION_UNSUPPORTED = 29,
    KHAOZ_TILES_REASON_MANIFEST_MIGRATION_MISSING = 30,
    KHAOZ_TILES_REASON_MANIFEST_MIGRATION_RETURNED_NULL = 31,
    KHAOZ_TILES_REASON_MANIFEST_EMPTY = 32,
    KHAOZ_TILES_REASON_MANIFEST_PLANE_COUNT_INVALID = 33,
    KHAOZ_TILES_REASON_MANIFEST_TILE_SIZE_INVALID = 34,
    KHAOZ_TILES_REASON_MANIFEST_ID_MISSING = 35,
    KHAOZ_TILES_REASON_REGION_READ_FAILED = 36,
    KHAOZ_TILES_REASON_PREFAB_SIZE_NON_POSITIVE = 37,
    KHAOZ_TILES_REASON_PREFAB_PLANE_COUNT_NON_POSITIVE = 38,
    KHAOZ_TILES_REASON_PREFAB_PLANE_COUNT_MISMATCH = 39,
    KHAOZ_TILES_REASON_PREFAB_LAYER_COUNT_MISMATCH = 40,
    KHAOZ_TILES_REASON_PREFAB_OBJECT_OUTSIDE_BOUNDS = 41,
    KHAOZ_TILES_REASON_PREFAB_OBJECT_PLANE_OUTSIDE_RANGE = 42,
    KHAOZ_TILES_REASON_PREFAB_MARKER_OUTSIDE_BOUNDS = 43,
    KHAOZ_TILES_REASON_PREFAB_MARKER_PLANE_OUTSIDE_RANGE = 44,
    KHAOZ_TILES_REASON_PREFAB_EMPTY = 45,
    KHAOZ_TILES_REASON_PREFAB_JSON_MALFORMED = 46,
    KHAOZ_TILES_REASON_PREFAB_READ_FAILED = 47,
    KHAOZ_TILES_REASON_CATALOG_JSON_MALFORMED = 48,
    KHAOZ_TILES_REASON_CATALOG_SCHEMA_MISMATCH = 49,
    KHAOZ_TILES_REASON_CATALOG_READ_FAILED = 50,
    KHAOZ_TILES_REASON_CATALOG_MATERIAL_ID_RESERVED = 51,
    KHAOZ_TILES_REASON_CATALOG_MATERIAL_DUPLICATE = 52,
    KHAOZ_TILES_REASON_CATALOG_ARCHETYPE_ID_MISSING = 53,
    KHAOZ_TILES_REASON_CATALOG_ARCHETYPE_DUPLICATE = 54,
    KHAOZ_TILES_REASON_CATALOG_WALK_SURFACE_NULL = 55,
    KHAOZ_TILES_REASON_CATALOG_COLLISION_HEIGHT_INVALID = 56,
    KHAOZ_TILES_REASON_CATALOG_WALK_SURFACE_NON_FINITE = 57,
    KHAOZ_TILES_REASON_CATALOG_WALK_SURFACE_BOUNDS_UNORDERED = 58,
    KHAOZ_TILES_REASON_CATALOG_ARCHETYPE_MISSING = 59,
    KHAOZ_TILES_REASON_STEEP_SELF_REFERENCE = 60,
    KHAOZ_TILES_REASON_STEEP_COMPANION_MISSING = 61,
    KHAOZ_TILES_REASON_STEEP_COMPANION_WATER = 62,
    KHAOZ_TILES_REASON_STEEP_FROM_OUTSIDE_RIGHT_ANGLE = 63,
    KHAOZ_TILES_REASON_STEEP_TO_OUTSIDE_RIGHT_ANGLE = 64,
    KHAOZ_TILES_REASON_STEEP_BAND_UNORDERED = 65,
    KHAOZ_TILES_REASON_STEEP_COSINES_COLLAPSED = 66,
    KHAOZ_TILES_REASON_PGM_READ_FAILED = 67,
    KHAOZ_TILES_REASON_PGM_MAGIC_UNSUPPORTED = 68,
    KHAOZ_TILES_REASON_PGM_DIMENSIONS_NON_POSITIVE = 69,
    KHAOZ_TILES_REASON_PGM_MAX_VALUE_OUTSIDE_RANGE = 70,
    KHAOZ_TILES_REASON_PGM_RASTER_DELIMITER_MISSING = 71,
    KHAOZ_TILES_REASON_PGM_RASTER_TRUNCATED = 72,
    KHAOZ_TILES_REASON_PGM_HEADER_SEPARATOR_MISSING = 73,
    KHAOZ_TILES_REASON_PGM_HEADER_INTEGER_MALFORMED = 74,
    KHAOZ_TILES_REASON_PGM_HEADER_INTEGER_OVERFLOW = 75,
    KHAOZ_TILES_REASON_CLEARANCE_MESH_ROOT_ROOTED = 76,
    KHAOZ_TILES_REASON_CLEARANCE_MESH_ROOT_BACKSLASH = 77,
    KHAOZ_TILES_REASON_CLEARANCE_CELL_SIZE_OUTSIDE_RANGE = 78,
    KHAOZ_TILES_REASON_CLEARANCE_WAIVER_TAG_BLANK = 79,
    KHAOZ_TILES_REASON_CLEARANCE_RULE_DUPLICATE = 80,
    KHAOZ_TILES_REASON_CLEARANCE_MESH_ROOT_REQUIRED = 81,
    KHAOZ_TILES_REASON_CLEARANCE_RULE_MISSING = 82,
    KHAOZ_TILES_REASON_CLEARANCE_RULE_NULL = 83,
    KHAOZ_TILES_REASON_CLEARANCE_RULE_NAME_BLANK = 84,
    KHAOZ_TILES_REASON_CLEARANCE_TOLERANCE_INVALID = 85,
    KHAOZ_TILES_REASON_CLEARANCE_TAGS_EMPTY = 86,
    KHAOZ_TILES_REASON_CLEARANCE_TAG_BLANK = 87,
    KHAOZ_TILES_REASON_CLEARANCE_RULES_NULL = 88,
    KHAOZ_TILES_REASON_CLEARANCE_MESH_ROOT_NULL = 89,
    KHAOZ_TILES_REASON_CLEARANCE_BLOCK_MISSING = 90,
    KHAOZ_TILES_REASON_FOLIAGE_ID_BLANK = 91,
    KHAOZ_TILES_REASON_FOLIAGE_PLANE_NEGATIVE = 92,
    KHAOZ_TILES_REASON_FOLIAGE_ORIGIN_NON_FINITE = 93,
    KHAOZ_TILES_REASON_FOLIAGE_CELL_SIZE_INVALID = 94,
    KHAOZ_TILES_REASON_FOLIAGE_DIMENSIONS_NON_POSITIVE = 95,
    KHAOZ_TILES_REASON_FOLIAGE_SAMPLE_LIMIT_EXCEEDED = 96,
    KHAOZ_TILES_REASON_FOLIAGE_DENSITY_LENGTH_MISMATCH = 97,
    KHAOZ_TILES_REASON_FOLIAGE_SPACING_INVALID = 98,
    KHAOZ_TILES_REASON_FOLIAGE_SCALE_RANGE_INVALID = 99,
    KHAOZ_TILES_REASON_FOLIAGE_ROOT_OFFSET_NON_FINITE = 100,
    KHAOZ_TILES_REASON_FOLIAGE_DOOR_CLEARANCE_INVALID = 101,
    KHAOZ_TILES_REASON_FOLIAGE_EDGE_FADE_INVALID = 102,
    KHAOZ_TILES_REASON_FOLIAGE_ARCHETYPES_EMPTY = 103,
    KHAOZ_TILES_REASON_FOLIAGE_ARCHETYPE_ID_BLANK = 104,
    KHAOZ_TILES_REASON_FOLIAGE_ARCHETYPE_DUPLICATE = 105,
    KHAOZ_TILES_REASON_FOLIAGE_WEIGHT_INVALID = 106,
    KHAOZ_TILES_REASON_FOLIAGE_TOTAL_WEIGHT_NON_FINITE = 107,
    KHAOZ_TILES_REASON_FOLIAGE_UNDERLAY_VOID = 108,
    KHAOZ_TILES_REASON_FOLIAGE_LAYER_NULL = 109,
    KHAOZ_TILES_REASON_FOLIAGE_ARCHETYPES_NULL = 110,
    KHAOZ_TILES_REASON_FOLIAGE_ARCHETYPE_NULL = 111,
    KHAOZ_TILES_REASON_FOLIAGE_LAYER_DUPLICATE = 112,
    KHAOZ_TILES_REASON_FOLIAGE_PLANE_OUTSIDE_WORLD = 113,
    KHAOZ_TILES_REASON_FOLIAGE_DENSITY_NULL = 114,
    KHAOZ_TILES_REASON_FOLIAGE_LAYER_MISSING = 115,
    KHAOZ_TILES_REASON_FOLIAGE_CATALOG_ARCHETYPE_MISSING = 116,
    KHAOZ_TILES_REASON_FOLIAGE_CATALOG_UNDERLAY_MISSING = 117,
    KHAOZ_TILES_REASON_CATALOG_EDIT_HEIGHT_INVALID = 118,
    KHAOZ_TILES_REASON_CATALOG_EDIT_JSON_MALFORMED = 119,
    KHAOZ_TILES_REASON_CATALOG_EDIT_READ_FAILED = 120,
    KHAOZ_TILES_REASON_CATALOG_EDIT_NOT_OBJECT = 121,
    KHAOZ_TILES_REASON_CATALOG_EDIT_ARCHETYPES_MISSING = 122,
    KHAOZ_TILES_REASON_CATALOG_EDIT_ARCHETYPE_DUPLICATE = 123,
    KHAOZ_TILES_REASON_CATALOG_EDIT_HEIGHT_DUPLICATE = 124,
    KHAOZ_TILES_REASON_SESSION_OPEN_FAILED = 125,
    KHAOZ_TILES_REASON_SESSION_WORLD_EXISTS = 126,
    KHAOZ_TILES_REASON_SESSION_NOT_OPEN = 127,
    KHAOZ_TILES_REASON_SESSION_CLEARANCE_FAILED = 128,
    KHAOZ_TILES_REASON_PREFAB_DIRECTORY_MISSING = 129,
    KHAOZ_TILES_REASON_GROUND_MATERIAL_LAYER_LIMIT_EXCEEDED = 130,
    KHAOZ_TILES_REASON_GROUND_MATERIAL_TEXTURE_SIZE_MISMATCH = 131,
    KHAOZ_TILES_REASON_GROUND_MATERIAL_TEXTURE_SOURCE_MISSING = 132,
    KHAOZ_TILES_REASON_COLOUR_NULL = 133,
    KHAOZ_TILES_REASON_COLOUR_SHAPE_INVALID = 134,
    KHAOZ_TILES_REASON_COLOUR_DIGIT_INVALID = 135,
    KHAOZ_TILES_REASON_COLLIDER_COLLISION_HEIGHT_MISSING = 136,
    KHAOZ_TILES_REASON_CATALOG_COLLISION_BOX_KIND_UNSUPPORTED = 137,
    KHAOZ_TILES_REASON_CATALOG_COLLISION_BOX_NULL = 138,
    KHAOZ_TILES_REASON_CATALOG_COLLISION_BOX_NON_FINITE = 139,
    KHAOZ_TILES_REASON_CATALOG_COLLISION_BOX_BOUNDS_UNORDERED = 140,
    KHAOZ_TILES_REASON_GROUND_MATERIAL_HEIGHT_SHARPNESS_WITHOUT_HEIGHT = 141,
    KHAOZ_TILES_REASON_GROUND_MATERIAL_HEIGHT_SHARPNESS_OUTSIDE_RANGE = 142,
    KHAOZ_TILES_REASON_GROUND_MATERIAL_FEATHER_WIDTH_INVALID = 143,
    KHAOZ_TILES_REASON_GROUND_MATERIAL_FEATHER_BREAKUP_OUTSIDE_RANGE = 144,
    KHAOZ_TILES_REASON_GROUND_MATERIAL_ANTI_TILING_UNDEFINED = 145,
    KHAOZ_TILES_REASON_OBJECT_ALREADY_PLACED = 146,
    KHAOZ_TILES_REASON_MARKER_ALREADY_PLACED = 147,
    KHAOZ_TILES_REASON_PLANE_ALREADY_PLACED = 148,
    KHAOZ_TILES_REASON_LAYER_ALREADY_PLACED = 149,
    KHAOZ_TILES_REASON_WORLD_FILE_LIMIT_EXCEEDED = 150,
    KHAOZ_TILES_REASON_WORLD_FILE_PATH_UNSAFE = 151,
    KHAOZ_TILES_REASON_PREFAB_FOOTPRINT_TOO_LARGE = 152,
    KHAOZ_TILES_REASON_WORLD_SAVE_LOCK_BUSY = 153,
    KHAOZ_TILES_REASON_WORLD_SAVE_LOCK_UNAVAILABLE = 154,
    KHAOZ_TILES_REASON_WORLD_SAVE_REGION_UNAVAILABLE = 155,
    KHAOZ_TILES_REASON_WORLD_SAVE_IO_FAILED = 156,
    KHAOZ_TILES_REASON_WORLD_CHANGED_ON_DISK = 157,
    KHAOZ_TILES_REASON_WORLD_SAVE_REQUIRES_LOADED_REGIONS = 158,
    KHAOZ_TILES_REASON_WORLD_SAVE_READ_BACK_MISMATCH = 159,
};

/* Detail uses a little-endian u32 count followed by (u16 tag, u8 type, u8 present, u32 byte length, payload). */
/* Rows use a u32 count and u32 byte length before each ordered payload. */
enum khaoz_tiles_wire_type {
    KHAOZ_TILES_WIRE_BOOL = 1,
    KHAOZ_TILES_WIRE_U16 = 3,
    KHAOZ_TILES_WIRE_I32 = 7,
    KHAOZ_TILES_WIRE_I64 = 8,
    KHAOZ_TILES_WIRE_F32 = 9,
    KHAOZ_TILES_WIRE_UTF8 = 11,
    KHAOZ_TILES_WIRE_BYTES = 12,
    KHAOZ_TILES_WIRE_ROWS = 15,
    KHAOZ_TILES_WIRE_RAW_UTF16_LE = 16,
    KHAOZ_TILES_WIRE_REGION_COORD = 17,
    KHAOZ_TILES_WIRE_TILE_COORD = 18
};

/* Text is UTF-8 or raw UTF-16LE. Absent fields carry zero bytes. Coordinates are consecutive i32 values. */
enum khaoz_tiles_refusal_field {
    KHAOZ_TILES_FIELD_SOURCE = 1,                    /* text */
    KHAOZ_TILES_FIELD_FIELD = 2,                     /* text */
    KHAOZ_TILES_FIELD_EXPECTED_HASH = 3,             /* text */
    KHAOZ_TILES_FIELD_ACTUAL_HASH = 4,               /* text */
    KHAOZ_TILES_FIELD_FIRST_SOURCE = 5,              /* text */
    KHAOZ_TILES_FIELD_SCHEMA_FIELDS = 6,             /* rows */
    KHAOZ_TILES_FIELD_SCHEMA_FINDINGS = 7,           /* rows */
    KHAOZ_TILES_FIELD_INNER_CAUSE = 8,               /* rows */
    KHAOZ_TILES_FIELD_TILE_X = 9,                    /* i32 */
    KHAOZ_TILES_FIELD_TILE_Z = 10,                   /* i32 */
    KHAOZ_TILES_FIELD_WORLD_DIRECTORY = 11,          /* text */
    KHAOZ_TILES_FIELD_ACTUAL_PLANE_COUNT = 12,       /* i32 */
    KHAOZ_TILES_FIELD_EXPECTED_PLANE_COUNT = 13,     /* i32 */
    KHAOZ_TILES_FIELD_ARCHETYPE_ID = 14,             /* text */
    KHAOZ_TILES_FIELD_COLLISION_KIND = 15,           /* i32 */
    KHAOZ_TILES_FIELD_ARCHETYPE_IDS = 16,            /* rows */
    KHAOZ_TILES_FIELD_TILE = 17,                     /* tile coord */
    KHAOZ_TILES_FIELD_PLANE_COUNT = 18,              /* i32 */
    KHAOZ_TILES_FIELD_MARKER_NAME = 19,              /* text */
    KHAOZ_TILES_FIELD_ACTUAL_REGION = 20,            /* region coord */
    KHAOZ_TILES_FIELD_TILE_SIZE = 21,                /* f32 */
    KHAOZ_TILES_FIELD_FORMAT_VERSION = 22,           /* i32 */
    KHAOZ_TILES_FIELD_SUPPORTED_FORMAT_VERSION = 23, /* i32 */
    KHAOZ_TILES_FIELD_MIGRATION_FROM = 24,           /* i32 */
    KHAOZ_TILES_FIELD_MIGRATION_TO = 25,             /* i32 */
    KHAOZ_TILES_FIELD_LAYER_NAME = 26,               /* text */
    KHAOZ_TILES_FIELD_ACTUAL_BYTE_COUNT = 27,        /* i32 */
    KHAOZ_TILES_FIELD_EXPECTED_BYTE_COUNT = 28,      /* i32 */
    KHAOZ_TILES_FIELD_RESOURCE_NAME = 29,            /* text */
    KHAOZ_TILES_FIELD_WORLD_ID = 30,                 /* text */
    KHAOZ_TILES_FIELD_ISSUE_COUNT = 31,              /* i32 */
    KHAOZ_TILES_FIELD_ISSUES = 32,                   /* rows */
    KHAOZ_TILES_FIELD_PREFAB_NAME = 33,              /* text */
    KHAOZ_TILES_FIELD_WIDTH = 34,                    /* i32 */
    KHAOZ_TILES_FIELD_HEIGHT = 35,                   /* i32 */
    KHAOZ_TILES_FIELD_ACTUAL_COUNT = 36,             /* i32 */
    KHAOZ_TILES_FIELD_EXPECTED_COUNT = 37,           /* i32 */
    KHAOZ_TILES_FIELD_MATERIAL_ID = 38,              /* u16 */
    KHAOZ_TILES_FIELD_MATERIAL_NAME = 39,            /* text */
    KHAOZ_TILES_FIELD_MATERIAL_COUNT = 40,           /* i32 */
    KHAOZ_TILES_FIELD_MAXIMUM_MATERIAL_COUNT = 41,   /* i32 */
    KHAOZ_TILES_FIELD_REFERENCE_MATERIAL_ID = 42,    /* u16 */
    KHAOZ_TILES_FIELD_REFERENCE_MATERIAL_NAME = 43,  /* text */
    KHAOZ_TILES_FIELD_EXPECTED_WIDTH = 44,           /* i32 */
    KHAOZ_TILES_FIELD_EXPECTED_HEIGHT = 45,          /* i32 */
    KHAOZ_TILES_FIELD_TEXTURE_PATH = 46,             /* text */
    KHAOZ_TILES_FIELD_COLOUR_TEXT = 47,              /* text */
    KHAOZ_TILES_FIELD_CHARACTER_INDEX = 48,          /* i32 */
    KHAOZ_TILES_FIELD_CHARACTER = 49,                /* u16 */
    KHAOZ_TILES_FIELD_SURFACE_INDEX = 50,            /* i32 */
    KHAOZ_TILES_FIELD_COLLISION_BOX_INDEX = 51,      /* i32 */
    KHAOZ_TILES_FIELD_VALUE = 52,                    /* f32 */
    KHAOZ_TILES_FIELD_MIN_FIELD = 53,                /* text */
    KHAOZ_TILES_FIELD_MAX_FIELD = 54,                /* text */
    KHAOZ_TILES_FIELD_MINIMUM = 55,                  /* f32 */
    KHAOZ_TILES_FIELD_MAXIMUM = 56,                  /* f32 */
    KHAOZ_TILES_FIELD_COMPANION_MATERIAL_ID = 57,    /* u16 */
    KHAOZ_TILES_FIELD_COMPANION_MATERIAL_NAME = 58,  /* text */
    KHAOZ_TILES_FIELD_FROM_DEGREES = 59,             /* f32 */
    KHAOZ_TILES_FIELD_TO_DEGREES = 60,               /* f32 */
    KHAOZ_TILES_FIELD_FROM_IS_DEFAULT = 61,          /* bool */
    KHAOZ_TILES_FIELD_TO_IS_DEFAULT = 62,            /* bool */
    KHAOZ_TILES_FIELD_EXPECTED_MAGIC = 63,           /* text */
    KHAOZ_TILES_FIELD_ACTUAL_MAGIC = 64,             /* bytes */
    KHAOZ_TILES_FIELD_MAX_VALUE = 65,                /* i32 */
    KHAOZ_TILES_FIELD_BYTE_OFFSET = 66,              /* i32 */
    KHAOZ_TILES_FIELD_BITS_PER_SAMPLE = 67,          /* i32 */
    KHAOZ_TILES_FIELD_REQUIRED_BYTE_COUNT = 68,      /* i64 */
    KHAOZ_TILES_FIELD_AVAILABLE_BYTE_COUNT = 69,     /* i64 */
    KHAOZ_TILES_FIELD_PARSED_VALUE = 70,             /* i64 */
    KHAOZ_TILES_FIELD_MESH_ROOT = 71,                /* text */
    KHAOZ_TILES_FIELD_RESOLVED_MESH_ROOT = 72,       /* text */
    KHAOZ_TILES_FIELD_OVERLAPS = 73,                 /* rows */
    KHAOZ_TILES_FIELD_CELL_SIZE = 74,                /* f32 */
    KHAOZ_TILES_FIELD_WAIVER_TAG = 75,               /* text */
    KHAOZ_TILES_FIELD_RULE_NAME = 76,                /* text */
    KHAOZ_TILES_FIELD_RULE_COUNT = 77,               /* i32 */
    KHAOZ_TILES_FIELD_RULE_INDEX = 78,               /* i32 */
    KHAOZ_TILES_FIELD_TOLERANCE = 79,                /* f32 */
    KHAOZ_TILES_FIELD_TAG_COUNT = 80,                /* i32 */
    KHAOZ_TILES_FIELD_TAG_INDEX = 81,                /* i32 */
    KHAOZ_TILES_FIELD_TAG = 82,                      /* text */
    KHAOZ_TILES_FIELD_REQUIRED_TOOLS = 83,           /* rows */
    KHAOZ_TILES_FIELD_LAYER_ID = 84,                 /* text */
    KHAOZ_TILES_FIELD_LAYER_INDEX = 85,              /* i32 */
    KHAOZ_TILES_FIELD_ORIGIN_X = 86,                 /* f32 */
    KHAOZ_TILES_FIELD_ORIGIN_Z = 87,                 /* f32 */
    KHAOZ_TILES_FIELD_SAMPLE_COUNT = 88,             /* i64 */
    KHAOZ_TILES_FIELD_MAXIMUM_SAMPLE_COUNT = 89,     /* i32 */
    KHAOZ_TILES_FIELD_SPACING = 90,                  /* f32 */
    KHAOZ_TILES_FIELD_SCALE_MIN = 91,                /* f32 */
    KHAOZ_TILES_FIELD_SCALE_MAX = 92,                /* f32 */
    KHAOZ_TILES_FIELD_ROOT_OFFSET = 93,              /* f32 */
    KHAOZ_TILES_FIELD_DOOR_CLEARANCE = 94,           /* f32 */
    KHAOZ_TILES_FIELD_EDGE_FADE = 95,                /* f32 */
    KHAOZ_TILES_FIELD_ARCHETYPE_COUNT = 96,          /* i32 */
    KHAOZ_TILES_FIELD_ARCHETYPE_INDEX = 97,          /* i32 */
    KHAOZ_TILES_FIELD_WEIGHT = 98,                   /* f32 */
    KHAOZ_TILES_FIELD_TOTAL_WEIGHT = 99,             /* f32 */
    KHAOZ_TILES_FIELD_PARAM_NAME = 100,              /* text */
    KHAOZ_TILES_FIELD_FOLIAGE_EXPECTED_COUNT = 101,  /* i64 */
    KHAOZ_TILES_FIELD_LIMIT = 102,                   /* i64 */
    KHAOZ_TILES_FIELD_ACTUAL = 103,                  /* i64 */
    KHAOZ_TILES_FIELD_DISK_ADDED_REGIONS = 104,      /* region coord rows */
    KHAOZ_TILES_FIELD_DISK_REMOVED_REGIONS = 105,    /* region coord rows */
    KHAOZ_TILES_FIELD_DISK_CHANGED_REGIONS = 106,    /* region coord rows */
    KHAOZ_TILES_FIELD_DISK_OTHER_MANIFEST = 107,     /* bool */
    KHAOZ_TILES_FIELD_DISK_REGION_COMPARABLE = 108,  /* bool */
    KHAOZ_TILES_FIELD_FILE_SYSTEM_ERROR = 109,       /* i64 */
};

/* Collision-map patches take REMOVE and UPSERT. */
enum khaoz_tiles_action { KHAOZ_TILES_REMOVE = 1, KHAOZ_TILES_UPSERT = 2 };
enum khaoz_tiles_selection { KHAOZ_TILES_NONE = 0, KHAOZ_TILES_BUILDING = 1, KHAOZ_TILES_COMPLETE = 2 };
enum khaoz_tiles_membership { KHAOZ_TILES_RESIDENT = 1, KHAOZ_TILES_UNLOADED = 2, KHAOZ_TILES_ABSENT = 3 };
enum khaoz_tiles_operation {
    KHAOZ_TILES_FIELDS = 1,
    KHAOZ_TILES_REGION = 2,
    KHAOZ_TILES_WORLD_IDENTITY = 3,
    KHAOZ_TILES_CATALOG = 4,
    KHAOZ_TILES_RESIDENTS = 5,
    KHAOZ_TILES_MANIFEST = 6,
    KHAOZ_TILES_MEMBERSHIP = 7,
    KHAOZ_TILES_CATALOG_IDENTITY = 8
};
enum khaoz_tiles_admission_reason {
    KHAOZ_TILES_WRONG_FAMILY = 1,
    KHAOZ_TILES_WRONG_LINEAGE = 2,
    KHAOZ_TILES_WRONG_BINDING = 3,
    KHAOZ_TILES_INCOMPLETE_SCOPE = 4,
    KHAOZ_TILES_UNCOVERED_FIELD = 5,
    KHAOZ_TILES_STALE_BASE = 6,
    KHAOZ_TILES_CATALOG_UNAVAILABLE = 8,
    KHAOZ_TILES_CATALOG_NOT_BUILDING = 9,
    KHAOZ_TILES_CATALOG_ORDINAL = 10,
    KHAOZ_TILES_CATALOG_INCOMPLETE = 11,
    KHAOZ_TILES_HASH_CASE_MISMATCH = 13
};

typedef struct khaoz_tiles_read_context {
    uint32_t byte_size;
    uint32_t abi_version;
    uint64_t expected_lineage;
    uint64_t expected_binding;
} khaoz_tiles_read_context;

/* What a block holds. The values of a layer, or the rows of one list of a region with their texts. */
enum khaoz_tiles_block_kind {
    KHAOZ_TILES_BLOCK_BYTES = 1,
    KHAOZ_TILES_BLOCK_SHORTS = 2,
    KHAOZ_TILES_BLOCK_OBJECTS = 3,
    KHAOZ_TILES_BLOCK_MARKERS = 4
};

/* A run of UTF-16 units in the block of its row, counted in units from the start of its texts. No unit is changed or */
/* checked, so half a surrogate pair stays what it is. A null text has the length KHAOZ_TILES_NO_TEXT and offset 0. */
typedef struct khaoz_tiles_text_place {
    uint32_t offset;
    uint32_t length;
} khaoz_tiles_text_place;

#define KHAOZ_TILES_NO_TEXT 0xFFFFFFFFu

/* Tags are one run of units: their count in two units, low half first, then for each its length in two units and its */
/* own units. A null tag has the length KHAOZ_TILES_NO_TEXT. A null list has no run, an empty one has the count 0. */
typedef struct khaoz_tiles_object_slot {
    int64_t id;
    int32_t x;
    int32_t z;
    int32_t plane;
    int32_t rotation;
    khaoz_tiles_text_place archetype;
    khaoz_tiles_text_place tags;
} khaoz_tiles_object_slot;

typedef struct khaoz_tiles_marker_slot {
    int32_t x;
    int32_t z;
    int32_t plane;
    khaoz_tiles_text_place name;
    khaoz_tiles_text_place tags;
} khaoz_tiles_marker_slot;

/* A block has one holder in its token and one in every layer of a stored region that shares it. */
typedef struct khaoz_tiles_layer_counts {
    uint64_t buffers;
    uint64_t bytes;
    uint64_t holders;
} khaoz_tiles_layer_counts;

/* UTF-16 units, including isolated surrogates. Present distinguishes an empty text from a null text. */
typedef struct khaoz_tiles_text_view {
    const uint16_t* units;
    uint32_t count;
    uint8_t present;
    uint8_t reserved[3];
} khaoz_tiles_text_view;

enum khaoz_tiles_region_state {
    KHAOZ_TILES_REGION_GONE = 0,
    KHAOZ_TILES_REGION_LOADED = 1,
    KHAOZ_TILES_REGION_KNOWN = 2
};

/* Heights, underlay, overlay, overlay shape, overlay rotation and settings. Zero means an absent layer. */
typedef struct khaoz_tiles_plane_blocks {
    khaoz_worldstore_token layers[6];
} khaoz_tiles_plane_blocks;

/* Loaded regions bring every block. Zero is an empty list. A known region without a hash is taken, but its identity */
/* and its file are refused. The order of the loaded regions changes by an edit if one that came or left is an edit. */
typedef struct khaoz_tiles_region_blocks {
    int32_t rx;
    int32_t rz;
    uint8_t state;
    uint8_t cause;   /* A khaoz_worldstore_change_cause. */
    uint8_t arrived; /* An arrived region goes last even when it was loaded in the base. */
    uint8_t reserved;
    uint32_t plane_count;
    const khaoz_tiles_plane_blocks* planes;
    khaoz_worldstore_token objects;
    khaoz_worldstore_token markers;
    khaoz_tiles_text_view hash;
} khaoz_tiles_region_blocks;

typedef struct khaoz_tiles_world_header {
    khaoz_tiles_text_view id;
    khaoz_tiles_text_view display_name;
    const khaoz_tiles_text_view* catalog_paths;
    int64_t next_object_id;
    uint32_t catalog_path_count;
    int32_t plane_count;
    float tile_size;
    float plane_height;
} khaoz_tiles_world_header;

/* Null parts are kept. An empty byte view clears its part. The first hand-over needs a header, and zero as base and */
/* as lineage. */
typedef struct khaoz_tiles_handover {
    uint32_t byte_size;
    uint32_t abi_version;
    uint64_t lineage;
    uint64_t base;
    const khaoz_tiles_world_header* header;
    const khaoz_tiles_byte_view* foliage;
    const khaoz_tiles_byte_view* clearance;
    const khaoz_tiles_byte_view* index;
    const khaoz_tiles_byte_view* catalogs;
    const khaoz_tiles_region_blocks* regions;
    uint32_t region_count;
    uint32_t loaded_count;
} khaoz_tiles_handover;

typedef struct khaoz_tiles_publication_info {
    uint64_t lineage;
    uint64_t generation;
    uint64_t binding;
    uint32_t selection;
    uint32_t reserved;
} khaoz_tiles_publication_info;

typedef struct khaoz_tiles_requirement {
    uint32_t byte_size;
    uint32_t abi_version;
    khaoz_tiles_read_context context;
    int32_t rx;
    int32_t rz;
    int32_t plane;
    uint8_t operation;
    uint8_t layers;
    uint8_t objects;
    uint8_t markers;
} khaoz_tiles_requirement;

typedef struct khaoz_tiles_admission_result {
    uint64_t generation;
    uint32_t membership;
    uint8_t admitted;
    uint8_t canonical_valid;
    uint16_t reserved;
} khaoz_tiles_admission_result;

/* What the managed call throws at the first failing value of an admitted read. This is never a refusal. */
enum khaoz_tiles_outcome_kind {
    KHAOZ_TILES_OUTCOME_NONE = 0,
    KHAOZ_TILES_OUTCOME_ARGUMENT_OUT_OF_RANGE = 1,
    KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE = 2,
    KHAOZ_TILES_OUTCOME_NULL_REFERENCE = 3,
    KHAOZ_TILES_OUTCOME_INVALID_OPERATION = 4,
    KHAOZ_TILES_OUTCOME_ARGUMENT = 5
};
/* The managed parameter name of an argument failure. */
enum khaoz_tiles_outcome_parameter {
    KHAOZ_TILES_PARAMETER_NONE = 0,
    KHAOZ_TILES_PARAMETER_PLANE = 1,
    KHAOZ_TILES_PARAMETER_P = 2,
    KHAOZ_TILES_PARAMETER_AGENT_SIZE = 3,
    KHAOZ_TILES_PARAMETER_D = 4,
    KHAOZ_TILES_PARAMETER_N = 5,
    KHAOZ_TILES_PARAMETER_MAX_RADIUS = 6,
    KHAOZ_TILES_PARAMETER_START = 7,
    KHAOZ_TILES_PARAMETER_PLANE_COUNT = 8
};
enum khaoz_tiles_outcome_field {
    KHAOZ_TILES_OUTCOME_FIELD_NONE = 0,
    KHAOZ_TILES_OUTCOME_FIELD_HEIGHTS = 1,
    KHAOZ_TILES_OUTCOME_FIELD_UNDERLAY = 2,
    KHAOZ_TILES_OUTCOME_FIELD_OVERLAY = 3,
    KHAOZ_TILES_OUTCOME_FIELD_OVERLAY_SHAPE = 4,
    KHAOZ_TILES_OUTCOME_FIELD_OVERLAY_ROTATION = 5,
    KHAOZ_TILES_OUTCOME_FIELD_SETTINGS = 6,
    KHAOZ_TILES_OUTCOME_FIELD_OBJECTS = 7,
    KHAOZ_TILES_OUTCOME_FIELD_X_FAR_EDGE = 8,
    KHAOZ_TILES_OUTCOME_FIELD_Z_FAR_EDGE = 9,
    KHAOZ_TILES_OUTCOME_FIELD_COLLISION_BOXES = 10
};
enum khaoz_tiles_outcome_presence {
    KHAOZ_TILES_OUTCOME_HAS_KEY = 1,
    KHAOZ_TILES_OUTCOME_HAS_PLANE = 2,
    KHAOZ_TILES_OUTCOME_HAS_INDEX = 4
};

/* An identifier counts only with its presence bit, zero included. Index is a layer element, or a slot over the whole */
/* unsigned range that a request can name. For KHAOZ_TILES_PARAMETER_N without a field it is the refused growth. */
typedef struct khaoz_tiles_product_outcome {
    uint8_t kind;
    uint8_t parameter;
    uint8_t field;
    uint8_t reserved;
    uint32_t presence;
    int32_t rx;
    int32_t rz;
    int32_t plane;
    uint32_t index;
} khaoz_tiles_product_outcome;

enum khaoz_tiles_file_tag { KHAOZ_TILES_ORIGINAL = 0, KHAOZ_TILES_MIGRATED_ORIGINAL = 1 };
enum khaoz_tiles_input_failure {
    KHAOZ_TILES_DUPLICATE_ROOT = 1,
    KHAOZ_TILES_UNICODE_DECODE = 3,
    KHAOZ_TILES_ARGUMENT_NULL = 4,
    KHAOZ_TILES_NULL_REFERENCE = 5,
    KHAOZ_TILES_INVALID_OPERATION = 6,
    KHAOZ_TILES_ARGUMENT_OUT_OF_RANGE = 7
};

typedef struct khaoz_tiles_region_coord {
    int32_t rx;
    int32_t rz;
} khaoz_tiles_region_coord;

typedef struct khaoz_tiles_tile_coord {
    int32_t x;
    int32_t z;
    int32_t plane;
} khaoz_tiles_tile_coord;

/* Legacy reads past unloaded regions and wraps at the signed minimum. Strict does neither. */
enum khaoz_tiles_corner_mode { KHAOZ_TILES_CORNER_LEGACY = 0, KHAOZ_TILES_CORNER_STRICT = 1 };
enum khaoz_tiles_corner_availability {
    KHAOZ_TILES_CORNER_MISSING = 0,
    KHAOZ_TILES_CORNER_KNOWN_UNLOADED = 1,
    KHAOZ_TILES_CORNER_AVAILABLE = 2
};

/* The managed TileDirection values. */
enum khaoz_tiles_direction {
    KHAOZ_TILES_DIRECTION_WEST = 0,
    KHAOZ_TILES_DIRECTION_EAST = 1,
    KHAOZ_TILES_DIRECTION_SOUTH = 2,
    KHAOZ_TILES_DIRECTION_NORTH = 3,
    KHAOZ_TILES_DIRECTION_SOUTHWEST = 4,
    KHAOZ_TILES_DIRECTION_SOUTHEAST = 5,
    KHAOZ_TILES_DIRECTION_NORTHWEST = 6,
    KHAOZ_TILES_DIRECTION_NORTHEAST = 7
};

/* Source centimetres are the stored value before the plane lift. Owner and source fields need has_owner. */
typedef struct khaoz_tiles_corner_sample {
    int16_t height_cm;
    int16_t source_cm;
    float height_metres;
    khaoz_tiles_region_coord owner;
    int32_t source_plane;
    uint8_t has_owner;
    uint8_t authored;
    uint8_t reserved[2];
} khaoz_tiles_corner_sample;

/* A legacy read fills only legacy. A strict read fills every other field. The first inspected_count keys are in */
/* owner, west, south, southwest order, and blocking_owner counts only when the corner is not available. */
typedef struct khaoz_tiles_corner_result {
    khaoz_tiles_corner_sample legacy;
    khaoz_tiles_corner_sample strict;
    khaoz_tiles_region_coord inspected[4];
    khaoz_tiles_region_coord blocking_owner;
    uint8_t inspected_count;
    uint8_t availability;
    uint8_t reserved[2];
} khaoz_tiles_corner_result;

/* World metres on one plane. */
typedef struct khaoz_tiles_height_request {
    uint32_t byte_size;
    uint32_t abi_version;
    float world_x;
    float world_z;
    int32_t plane;
} khaoz_tiles_height_request;

typedef struct khaoz_tiles_height_result {
    float height_metres;
    uint8_t found;
    uint8_t reserved[3];
} khaoz_tiles_height_result;

/* Lattice corners of one plane, both ends of each axis included. A first corner past the last one is an empty range. */
typedef struct khaoz_tiles_corner_range {
    uint32_t byte_size;
    uint32_t abi_version;
    int32_t plane;
    int32_t x0;
    int32_t x1;
    int32_t z0;
    int32_t z1;
} khaoz_tiles_corner_range;

/* The four corners of a tile, then the midpoint of each edge. */
enum khaoz_tiles_lattice_point {
    KHAOZ_TILES_LATTICE_SW = 0,
    KHAOZ_TILES_LATTICE_SE = 1,
    KHAOZ_TILES_LATTICE_NW = 2,
    KHAOZ_TILES_LATTICE_NE = 3,
    KHAOZ_TILES_LATTICE_MID_S = 4,
    KHAOZ_TILES_LATTICE_MID_E = 5,
    KHAOZ_TILES_LATTICE_MID_N = 6,
    KHAOZ_TILES_LATTICE_MID_W = 7
};

typedef struct khaoz_tiles_vec3 {
    float x;
    float y;
    float z;
} khaoz_tiles_vec3;

/* include_no_draw is 0 or 1. With 1 the call never reads the settings and also cuts NoDraw ground. */
typedef struct khaoz_tiles_cell_request {
    uint32_t byte_size;
    uint32_t abi_version;
    khaoz_tiles_tile_coord tile;
    uint8_t include_no_draw;
    uint8_t reserved[3];
} khaoz_tiles_cell_request;

/* A field the managed call does not read for the request is zero. The split follows authored_shape, the cut is */
/* full without an overlay. With include_no_draw, drawable only says that the tile has an underlay. */
typedef struct khaoz_tiles_cell_desc {
    uint16_t underlay;
    uint16_t overlay;
    uint8_t settings;
    uint8_t authored_shape;
    uint8_t raw_rotation;
    uint8_t effective_cut;
    uint8_t split_sw_ne;
    uint8_t drawable;
    uint8_t reserved[2];
    uint32_t triangle_count;
} khaoz_tiles_cell_desc;

/* Lattice labels, counterclockwise seen from above. The overlay flag paints only when the cell has an overlay. */
typedef struct khaoz_tiles_lattice_triangle {
    uint8_t a;
    uint8_t b;
    uint8_t c;
    uint8_t overlay;
} khaoz_tiles_lattice_triangle;

typedef struct khaoz_tiles_triangle_buffers {
    khaoz_tiles_lattice_triangle* triangles;
    uint32_t triangle_capacity;
    uint32_t reserved;
} khaoz_tiles_triangle_buffers;

typedef struct khaoz_tiles_triangle_counts {
    uint32_t triangles_written;
    uint32_t triangles_required;
} khaoz_tiles_triangle_counts;

/* Each capacity counts elements of its own array. */
typedef struct khaoz_tiles_mesh_buffers {
    khaoz_tiles_vec3* positions;
    int32_t* indices;
    uint32_t position_capacity;
    uint32_t index_capacity;
} khaoz_tiles_mesh_buffers;

typedef struct khaoz_tiles_mesh_counts {
    uint32_t positions_written;
    uint32_t positions_required;
    uint32_t indices_written;
    uint32_t indices_required;
} khaoz_tiles_mesh_counts;

/* The position is relative to a whole tile. A label above 7 reads as the southwest corner. */
typedef struct khaoz_tiles_lattice_request {
    uint32_t byte_size;
    uint32_t abi_version;
    khaoz_tiles_tile_coord tile;
    int32_t origin_x;
    int32_t origin_z;
    uint8_t point;
    uint8_t reserved[3];
} khaoz_tiles_lattice_request;

/* World metres on one plane. The direction need not have unit length. The limit is measured along it. */
typedef struct khaoz_tiles_ray_request {
    uint32_t byte_size;
    uint32_t abi_version;
    int32_t plane;
    khaoz_tiles_vec3 origin;
    khaoz_tiles_vec3 direction;
    float max_metres;
} khaoz_tiles_ray_request;

typedef struct khaoz_tiles_ray_hit {
    khaoz_tiles_tile_coord tile;
    khaoz_tiles_vec3 point;
    float distance_metres;
    uint8_t found;
    uint8_t reserved[3];
} khaoz_tiles_ray_hit;

/* Quarter turns, and the yaw offset of the archetype. */
typedef struct khaoz_tiles_yaw_desc {
    uint32_t byte_size;
    uint32_t abi_version;
    int32_t rotation;
    float yaw_offset_degrees;
} khaoz_tiles_yaw_desc;

/* A supplied placement takes every value from the request and reads no catalog. An attached one names a slot in the */
/* object list of a resident region and takes the archetype that the object resolves to. */
enum khaoz_tiles_placement_mode { KHAOZ_TILES_PLACEMENT_SUPPLIED = 0, KHAOZ_TILES_PLACEMENT_ATTACHED = 1 };

/* The region and the slot belong to an attached request. The tile, the sizes, the rotation and the offset belong to */
/* a supplied one. The fields of the other mode are zero. Both use the origin, where the local anchor starts from. */
typedef struct khaoz_tiles_placement_desc {
    uint32_t byte_size;
    uint32_t abi_version;
    khaoz_tiles_region_coord region;
    uint32_t object_slot;
    khaoz_tiles_tile_coord anchor_tile;
    int32_t size_x;
    int32_t size_z;
    int32_t rotation;
    float yaw_offset_degrees;
    int32_t origin_x;
    int32_t origin_z;
    uint8_t mode;
    uint8_t reserved[3];
} khaoz_tiles_placement_desc;

/* The region, the slot, has_object, object_id and roof are zero for a supplied placement. From rotated_size_x to */
/* orientation every field is zero unless resolved is 1. The anchor is in world metres. The matrix holds M11 to M44 */
/* for row vectors, and the orientation X, Y, Z and W. It is the orientation of a box whose sizes turned with the */
/* object, so it is the identity when cos_yaw and sin_yaw are exact axes. */
typedef struct khaoz_tiles_placement_row {
    int64_t object_id;
    khaoz_tiles_region_coord region;
    uint32_t object_slot;
    khaoz_tiles_tile_coord anchor_tile;
    int32_t rotation;
    int32_t rotated_size_x;
    int32_t rotated_size_z;
    float yaw_radians;
    float cos_yaw;
    float sin_yaw;
    khaoz_tiles_vec3 anchor;
    float anchor_local_x;
    float anchor_local_z;
    float local_to_world[16];
    float orientation[4];
    uint8_t has_object;
    uint8_t resolved;
    uint8_t roof;
    uint8_t reserved;
} khaoz_tiles_placement_row;

/* Literal UTF-16LE without a terminator. Offset and length count bytes from the start of the text array, so both */
/* are even. An absent text has present 0 and zeros. An empty one has present 1 and length 0. */
typedef struct khaoz_tiles_text_range {
    uint32_t offset_bytes;
    uint32_t length_bytes;
    uint8_t present;
    uint8_t reserved[3];
} khaoz_tiles_text_range;

/* One surface slot of one object, named by the region, the plane and both slots. The slots index the whole object */
/* list of the region and the whole surface list of the archetype. The key is the one the archetype is listed under, */
/* which an edit of its id does not change. The mesh extents are metres about the anchor before the turn. The local */
/* anchor is metres from the southwest corner of the region. The world anchor is the one of a height query and too */
/* coarse far from the origin. top_y is anchor_y plus local_height, in metres. cos_yaw and sin_yaw are exact axes */
/* for a quarter turn, unlike the yaw of a placement row. valid is 0 for a null slot and for extents out of order, */
/* and then every field from mesh_min_x to roof is zero. */
typedef struct khaoz_tiles_walk_row {
    int64_t object_id;
    khaoz_tiles_region_coord region;
    int32_t plane;
    uint32_t object_slot;
    uint32_t surface_slot;
    khaoz_tiles_text_range archetype_key;
    khaoz_tiles_tile_coord anchor_tile;
    int32_t rotated_size_x;
    int32_t rotated_size_z;
    float mesh_min_x;
    float mesh_max_x;
    float mesh_min_z;
    float mesh_max_z;
    float anchor_local_x;
    float anchor_local_z;
    float legacy_world_x;
    float legacy_world_z;
    float anchor_y;
    float local_height;
    float top_y;
    float cos_yaw;
    float sin_yaw;
    uint8_t roof;
    uint8_t valid;
    uint8_t reserved[6];
} khaoz_tiles_walk_row;

/* The text capacity counts bytes. */
typedef struct khaoz_tiles_walk_buffers {
    khaoz_tiles_walk_row* rows;
    uint8_t* text;
    uint32_t row_capacity;
    uint32_t text_capacity;
} khaoz_tiles_walk_buffers;

typedef struct khaoz_tiles_walk_counts {
    uint32_t rows_written;
    uint32_t rows_required;
    uint32_t text_written;
    uint32_t text_required;
} khaoz_tiles_walk_counts;

/* One authored collision box: metres about the anchor and the ground under it, and degrees clockwise from above. */
typedef struct khaoz_tiles_box {
    float min_x;
    float max_x;
    float min_y;
    float max_y;
    float min_z;
    float max_z;
    float yaw_degrees;
} khaoz_tiles_box;

/* A supplied box takes every value from the request and reads no catalog. An attached one names a slot in the object */
/* list of a resident region and a slot in the box list of the archetype that the object resolves to. The mode is a */
/* khaoz_tiles_placement_mode, and the fields of the other mode are zero. */
typedef struct khaoz_tiles_box_request {
    uint32_t byte_size;
    uint32_t abi_version;
    khaoz_tiles_region_coord region;
    uint32_t object_slot;
    uint32_t box_slot;
    khaoz_tiles_tile_coord anchor_tile;
    int32_t size_x;
    int32_t size_z;
    int32_t rotation;
    float yaw_offset_degrees;
    khaoz_tiles_box box;
    uint8_t mode;
    uint8_t reserved[3];
} khaoz_tiles_box_request;

/* Every field is zero unless found is 1. The object id, the region, the plane and both slots are zero for a supplied */
/* box too. The slots index the whole object list of the region and the whole box list of the archetype. Metres are */
/* absolute. The orientation is X, Y, Z and W. A box whose whole turn takes each axis onto an axis has the identity */
/* and yaw_degrees 0, with its half extents along the world axes. */
typedef struct khaoz_tiles_placed_box {
    int64_t object_id;
    khaoz_tiles_region_coord region;
    int32_t plane;
    uint32_t object_slot;
    uint32_t box_slot;
    khaoz_tiles_vec3 centre;
    khaoz_tiles_vec3 half_extents;
    float bottom;
    float top;
    float yaw_degrees;
    float orientation[4];
    uint8_t found;
    uint8_t reserved[7];
} khaoz_tiles_placed_box;

typedef struct khaoz_tiles_box_buffers {
    khaoz_tiles_placed_box* boxes;
    uint32_t box_capacity;
    uint32_t reserved;
} khaoz_tiles_box_buffers;

typedef struct khaoz_tiles_box_counts {
    uint32_t boxes_written;
    uint32_t boxes_required;
} khaoz_tiles_box_counts;

/* What a static collider is made from, by the values of TileColliderKind. */
enum khaoz_tiles_collider_kind {
    KHAOZ_TILES_COLLIDER_GROUND = 0,
    KHAOZ_TILES_COLLIDER_WALL = 1,
    KHAOZ_TILES_COLLIDER_BLOCKED = 2,
    KHAOZ_TILES_COLLIDER_OBJECT = 3,
    KHAOZ_TILES_COLLIDER_WALK_SURFACE = 4
};

/* One static box for physics. The kind is a khaoz_tiles_collider_kind. The object slot indexes the whole object list */
/* of the region, and the part slot the whole box list of the archetype for an object or its surface list for a walk */
/* surface. Metres are absolute. The orientation is X, Y, Z and W. A box that turns onto the axes has the identity, */
/* with its half extents along the world axes. */
typedef struct khaoz_tiles_authored_row {
    int64_t object_id;
    khaoz_tiles_region_coord region;
    int32_t plane;
    uint32_t object_slot;
    uint32_t part_slot;
    khaoz_tiles_vec3 centre;
    khaoz_tiles_vec3 half_extents;
    float orientation[4];
    uint8_t kind;
    uint8_t reserved[3];
} khaoz_tiles_authored_row;

typedef struct khaoz_tiles_authored_buffers {
    khaoz_tiles_authored_row* boxes;
    khaoz_tiles_authored_row* decks;
    uint32_t box_capacity;
    uint32_t deck_capacity;
} khaoz_tiles_authored_buffers;

typedef struct khaoz_tiles_authored_counts {
    uint32_t boxes_written;
    uint32_t boxes_required;
    uint32_t decks_written;
    uint32_t decks_required;
} khaoz_tiles_authored_counts;

enum khaoz_tiles_mask_mode { KHAOZ_TILES_MASK_RECTANGLES = 0, KHAOZ_TILES_MASK_COMPONENTS = 1 };

/* One byte for each cell, 1 when the mask covers it and 0 when not. Cell x, z is byte z * width + x. The count is */
/* width times height, and either of them can be zero. */
typedef struct khaoz_tiles_mask_desc {
    uint32_t byte_size;
    uint32_t abi_version;
    const uint8_t* cells;
    uint32_t cell_count;
    int32_t width;
    int32_t height;
    uint32_t reserved;
} khaoz_tiles_mask_desc;

/* The far edges x + width and z + height are exclusive. */
typedef struct khaoz_tiles_water_rectangle {
    int32_t x;
    int32_t z;
    int32_t width;
    int32_t height;
} khaoz_tiles_water_rectangle;

/* One body and its part of the rectangle array. The height is zero unless has_surface is 1. */
typedef struct khaoz_tiles_water_body {
    float surface_y_metres;
    uint32_t rectangle_offset;
    uint32_t rectangle_count;
    uint8_t has_surface;
    uint8_t reserved[3];
} khaoz_tiles_water_body;

/* Each capacity counts elements of its own array. */
typedef struct khaoz_tiles_water_buffers {
    khaoz_tiles_water_body* bodies;
    khaoz_tiles_water_rectangle* rectangles;
    uint32_t body_capacity;
    uint32_t rectangle_capacity;
} khaoz_tiles_water_buffers;

typedef struct khaoz_tiles_water_counts {
    uint32_t bodies_written;
    uint32_t bodies_required;
    uint32_t rectangles_written;
    uint32_t rectangles_required;
} khaoz_tiles_water_counts;

enum khaoz_tiles_identity_kind {
    KHAOZ_TILES_IDENTITY_WORLD = 1,
    KHAOZ_TILES_IDENTITY_CATALOGS = 2,
    KHAOZ_TILES_IDENTITY_COMBINED = 3
};

/* Raw and invariant-lower UTF-16 share a code-unit count. Present distinguishes empty from null. */
typedef struct khaoz_tiles_hash_case {
    khaoz_tiles_region_coord key;
    const uint16_t* raw;
    const uint16_t* lower;
    uint32_t count;
    uint32_t present;
} khaoz_tiles_hash_case;

typedef struct khaoz_tiles_manifest_desc {
    uint32_t byte_size;
    uint32_t abi_version;
    const uint8_t* path;
    const uint8_t* bytes;
    uint32_t path_bytes;
    uint32_t count;
    uint32_t tag;
    uint32_t reserved;
} khaoz_tiles_manifest_desc;

typedef struct khaoz_tiles_region_input {
    uint32_t byte_size;
    uint32_t abi_version;
    const uint8_t* path;
    const uint8_t* bytes;
    uint32_t path_bytes;
    uint32_t count;
    khaoz_tiles_region_coord requested;
} khaoz_tiles_region_input;

typedef struct khaoz_tiles_manifest_buffers {
    uint8_t* rows;
    uint8_t* loaded;
    uint32_t row_capacity;
    uint32_t loaded_capacity;
} khaoz_tiles_manifest_buffers;

typedef struct khaoz_tiles_manifest_counts {
    uint64_t lineage;
    uint32_t rows_written;
    uint32_t rows_required;
    uint32_t loaded_written;
    uint32_t loaded_required;
} khaoz_tiles_manifest_counts;

typedef struct khaoz_tiles_region_buffers {
    uint8_t* rows;
    uint8_t* hash;
    uint32_t row_capacity;
    uint32_t hash_capacity;
} khaoz_tiles_region_buffers;

typedef struct khaoz_tiles_region_counts {
    uint64_t lineage;
    uint64_t revision;
    khaoz_tiles_region_coord key;
    uint32_t rows_written;
    uint32_t rows_required;
    uint32_t hash_written;
    uint32_t hash_required;
    uint32_t canonical_valid;
    uint32_t verified_original;
} khaoz_tiles_region_counts;

/* What no file can hold. A value that only a load would refuse has its reason of the world family. */
enum khaoz_tiles_write_reason {
    /* The field names the number, as in foliageLayers[0].archetypes[1].weight. */
    KHAOZ_TILES_WRITE_NUMBER_NOT_FINITE = 1,
    KHAOZ_TILES_WRITE_MARKER_NAME_MISSING = 2,
    KHAOZ_TILES_WRITE_REGION_HASH_MISSING = 3,
    /* A required object, marker or carried marker name is null. The field names its slot. */
    KHAOZ_TILES_WRITE_SLOT_EMPTY = 4,
    KHAOZ_TILES_WRITE_REGION_PAST_LAST_TILE = 5,
    KHAOZ_TILES_WRITE_PREFAB_PLANES_MISSING = 6
};

typedef struct khaoz_tiles_catalog_source {
    uint32_t byte_size;
    uint32_t abi_version;
    const uint8_t* name;
    const uint8_t* bytes;
    uint32_t name_bytes;
    uint32_t count;
    uint32_t is_file;
    uint32_t reserved;
} khaoz_tiles_catalog_source;

typedef struct khaoz_tiles_catalog_buffers {
    uint8_t* materials;
    uint8_t* archetypes;
    uint32_t material_capacity;
    uint32_t archetype_capacity;
} khaoz_tiles_catalog_buffers;

typedef struct khaoz_tiles_catalog_counts {
    uint64_t lineage;
    uint64_t binding;
    uint32_t materials_written;
    uint32_t materials_required;
    uint32_t archetypes_written;
    uint32_t archetypes_required;
} khaoz_tiles_catalog_counts;

/* An upsert carries all flags of the region by plane, then Z, then X. A removal carries none. */
typedef struct khaoz_tiles_map_region {
    khaoz_tiles_region_coord key;
    const uint16_t* flags;
    uint32_t flag_count;
    uint8_t action;
    uint8_t reserved[3];
} khaoz_tiles_map_region;

/* The order lists every region of the map after the changes, in the enumeration order of the managed map. */
typedef struct khaoz_tiles_map_patch {
    uint32_t byte_size;
    uint32_t abi_version;
    uint64_t lineage;
    uint64_t expected_base;
    const khaoz_tiles_map_region* regions;
    const khaoz_tiles_region_coord* order;
    uint32_t region_count;
    uint32_t order_count;
    int32_t plane_count;
    uint32_t reserved;
} khaoz_tiles_map_patch;

typedef struct khaoz_tiles_map_buffers {
    khaoz_tiles_region_coord* keys;
    uint16_t* flags;
    uint32_t key_capacity;
    uint32_t flag_capacity;
} khaoz_tiles_map_buffers;

typedef struct khaoz_tiles_map_counts {
    int32_t plane_count;
    uint32_t keys_written;
    uint32_t keys_required;
    uint32_t flags_written;
    uint32_t flags_required;
} khaoz_tiles_map_counts;

typedef struct khaoz_tiles_tile_rect {
    int32_t x;
    int32_t z;
    int32_t width;
    int32_t height;
} khaoz_tiles_tile_rect;

/* A full bake derives every region from the world alone. An incremental one starts from a prior flag map. */
enum khaoz_tiles_collision_mode { KHAOZ_TILES_COLLISION_FULL = 0, KHAOZ_TILES_COLLISION_INCREMENTAL = 1 };

/* Only an incremental request uses the prior map, its context, the dirty rectangle and the plane. They are zero in a */
/* full one. */
typedef struct khaoz_tiles_collision_request {
    uint32_t byte_size;
    uint32_t abi_version;
    khaoz_worldstore_token prior_map;
    khaoz_tiles_read_context prior_context;
    khaoz_tiles_tile_rect dirty;
    int32_t plane;
    uint8_t mode;
    uint8_t reserved[3];
} khaoz_tiles_collision_request;

/* The flags of one region in the flat array, by plane, then Z, then X. */
typedef struct khaoz_tiles_collision_region {
    khaoz_tiles_region_coord key;
    uint32_t flag_offset;
    uint32_t flag_count;
} khaoz_tiles_collision_region;

/* One change to the region dictionary of the managed map. KHAOZ_TILES_UPSERT adds a region, and KHAOZ_TILES_REMOVE */
/* drops one. */
typedef struct khaoz_tiles_collision_operation {
    khaoz_tiles_region_coord key;
    uint8_t action;
    uint8_t reserved[3];
} khaoz_tiles_collision_operation;

typedef struct khaoz_tiles_collision_buffers {
    khaoz_tiles_collision_region* regions;
    uint16_t* flags;
    khaoz_tiles_collision_operation* operations;
    uint32_t region_capacity;
    uint32_t flag_capacity;
    uint32_t operation_capacity;
    uint32_t reserved;
} khaoz_tiles_collision_buffers;

typedef struct khaoz_tiles_collision_counts {
    int32_t plane_count;
    uint32_t regions_written;
    uint32_t regions_required;
    uint32_t flags_written;
    uint32_t flags_required;
    uint32_t operations_written;
    uint32_t operations_required;
} khaoz_tiles_collision_counts;

/* A single search walks to its one goal, or to the nearest tile that it reaches. An ordered one walks to the nearest */
/* goal of a list, and the lowest index wins a tie. */
enum khaoz_tiles_path_mode { KHAOZ_TILES_PATH_SINGLE = 0, KHAOZ_TILES_PATH_ORDERED = 1 };

/* The planes on the start and the goals are ignored. A single search leaves the list empty and null, and an ordered */
/* one leaves goal zero. */
typedef struct khaoz_tiles_path_request {
    uint32_t byte_size;
    uint32_t abi_version;
    const khaoz_tiles_tile_coord* goals;
    uint32_t goal_count;
    int32_t plane;
    khaoz_tiles_tile_coord start;
    khaoz_tiles_tile_coord goal;
    int32_t agent_size;
    int32_t radius;
    uint8_t mode;
    uint8_t reserved[7];
} khaoz_tiles_path_request;

typedef struct khaoz_tiles_plane_tile {
    int32_t x;
    int32_t z;
} khaoz_tiles_plane_tile;

/* The window of one search and the end of its walk. The origin is the tile of the window with the lowest x and z. */
typedef struct khaoz_tiles_path_record {
    uint64_t search;
    int32_t plane;
    khaoz_tiles_plane_tile start;
    khaoz_tiles_plane_tile origin;
    khaoz_tiles_plane_tile endpoint;
    int32_t side;
    uint32_t length;
    uint32_t reserved;
} khaoz_tiles_path_record;

/* Element counts of the four scratch arrays. */
typedef struct khaoz_tiles_path_requirements {
    uint32_t distances;
    uint32_t parents;
    uint32_t queue;
    uint32_t goal_cells;
} khaoz_tiles_path_requirements;

/* Scratch that the caller owns and lends to one call at a time. Active and used are zero before the first search. */
/* Each completed search writes them, and khaoz_tiles_read_path needs them and the arrays unchanged. The reserved */
/* word of active has to be zero for both calls. */
typedef struct khaoz_tiles_path_workspace {
    uint32_t byte_size;
    uint32_t abi_version;
    int32_t* distances;
    uint8_t* parents;
    int32_t* queue;
    int32_t* goal_cells;
    uint32_t distance_capacity;
    uint32_t parent_capacity;
    uint32_t queue_capacity;
    uint32_t goal_cell_capacity;
    khaoz_tiles_path_record active;
    khaoz_tiles_path_requirements used;
} khaoz_tiles_path_workspace;

/* The goal index is -1 when no goal was reached and 0 for a single goal that was. */
typedef struct khaoz_tiles_path_result {
    khaoz_tiles_path_record path;
    int64_t expanded_cells;
    int32_t goal_index;
    uint32_t searches;
    uint8_t reached;
    uint8_t reserved[7];
} khaoz_tiles_path_result;

typedef struct khaoz_tiles_path_buffers {
    khaoz_tiles_tile_coord* steps;
    uint32_t step_capacity;
    uint32_t reserved;
} khaoz_tiles_path_buffers;

typedef struct khaoz_tiles_path_counts {
    uint32_t steps_written;
    uint32_t steps_required;
} khaoz_tiles_path_counts;

/* What a clearance check builds from a mesh. The bits are the products that its rules ask for. */
enum khaoz_tiles_clearance_demand { KHAOZ_TILES_CLEARANCE_SAMPLES = 1, KHAOZ_TILES_CLEARANCE_SOLID = 2 };

/* One mesh to acquire. The ordinal is the place of the row, counted from zero. The reference is the authored text, */
/* always present and never blank. */
typedef struct khaoz_tiles_clearance_input {
    uint32_t ordinal;
    uint8_t demand;
    uint8_t reserved[3];
    khaoz_tiles_text_range mesh_ref;
} khaoz_tiles_clearance_input;

/* The text capacity counts bytes. */
typedef struct khaoz_tiles_clearance_input_buffers {
    khaoz_tiles_clearance_input* rows;
    uint8_t* text;
    uint32_t row_capacity;
    uint32_t text_capacity;
} khaoz_tiles_clearance_input_buffers;

typedef struct khaoz_tiles_clearance_input_counts {
    uint32_t rows_written;
    uint32_t rows_required;
    uint32_t text_written;
    uint32_t text_required;
} khaoz_tiles_clearance_input_counts;

/* What the source gave for one mesh: its geometry, nothing, nothing although it reported success, or a refused */
/* argument. */
enum khaoz_tiles_acquisition {
    KHAOZ_TILES_ACQUISITION_LOADED = 0,
    KHAOZ_TILES_ACQUISITION_MISSING = 1,
    KHAOZ_TILES_ACQUISITION_NULL_SUCCESS = 2,
    KHAOZ_TILES_ACQUISITION_ARGUMENT_FAILURE = 3
};

/* One acquired mesh in its own frame, with three indices for each triangle. Both counts are zero unless the mesh is */
/* loaded. */
typedef struct khaoz_tiles_clearance_mesh_desc {
    uint32_t byte_size;
    uint32_t abi_version;
    const khaoz_tiles_vec3* positions;
    const int32_t* indices;
    uint32_t position_count;
    uint32_t index_count;
    uint32_t ordinal;
    uint8_t outcome;
    uint8_t reserved[3];
} khaoz_tiles_clearance_mesh_desc;

/* Which forms of its arithmetic the .NET runtime takes: whether a product and its sum round */
/* once, and whether a matrix is inverted in the SSE form. Each is 0 or 1. The caller finds both by what the runtime */
/* answers. Findings stay the same to the bit through it. */
typedef struct khaoz_tiles_clearance_math {
    uint32_t byte_size;
    uint32_t abi_version;
    uint8_t fused_steps;
    uint8_t sse_inverse;
    uint8_t reserved[2];
} khaoz_tiles_clearance_math;

enum khaoz_tiles_clearance_issue_code {
    KHAOZ_TILES_CLEARANCE_RULE_ISSUE = 1,
    KHAOZ_TILES_CLEARANCE_MESH_ISSUE = 2,
    KHAOZ_TILES_CLEARANCE_OVERLAP_ISSUE = 3
};
enum khaoz_tiles_clearance_side { KHAOZ_TILES_CLEARANCE_SUBJECT = 0, KHAOZ_TILES_CLEARANCE_OBSTACLE = 1 };
enum khaoz_tiles_clearance_mesh_failure {
    KHAOZ_TILES_CLEARANCE_MESH_NONE = 0,
    KHAOZ_TILES_CLEARANCE_MESH_BLANK_REFERENCE = 1,
    KHAOZ_TILES_CLEARANCE_MESH_MISSING = 2,
    KHAOZ_TILES_CLEARANCE_MESH_NULL_SUCCESS = 3,
    KHAOZ_TILES_CLEARANCE_MESH_ARGUMENT_FAILURE = 4,
    KHAOZ_TILES_CLEARANCE_MESH_PARTIAL_TRIANGLE = 5,
    KHAOZ_TILES_CLEARANCE_MESH_NO_TRIANGLES = 6,
    KHAOZ_TILES_CLEARANCE_MESH_POSITION_NOT_FINITE = 7,
    KHAOZ_TILES_CLEARANCE_MESH_INDEX_OUT_OF_RANGE = 8,
    KHAOZ_TILES_CLEARANCE_MESH_TOO_MANY_CELLS = 9
};
/* Place covers the region and both objects. */
enum khaoz_tiles_clearance_issue_presence {
    KHAOZ_TILES_CLEARANCE_HAS_PLACE = 1,
    KHAOZ_TILES_CLEARANCE_HAS_RESOURCE = 2,
    KHAOZ_TILES_CLEARANCE_HAS_ELEMENT = 4,
    KHAOZ_TILES_CLEARANCE_HAS_CELLS = 8
};

/* The archetype is the key that the object stores, which an edit of the archetype's id does not change. */
typedef struct khaoz_tiles_clearance_object {
    int64_t id;
    khaoz_tiles_tile_coord tile;
    khaoz_tiles_text_range archetype;
} khaoz_tiles_clearance_object;

/* A rule issue has the rule, the side that no archetype matches and the tags of that side, as a range of the tag */
/* array. A mesh issue has the id of the archetype, its authored mesh reference, the failure and, unless the */
/* reference is blank, the ordinal of the mesh. The element is the first position or index at fault, and the cells */
/* are the ones that the solid would need. An overlap has the rule, both objects, the depth in metres and the region */
/* of the subject's tile, which can differ from the region that lists the subject. All other fields are zero. */
typedef struct khaoz_tiles_clearance_issue {
    uint8_t code;
    uint8_t side;
    uint8_t mesh_failure;
    uint8_t presence;
    uint32_t tag_offset;
    uint32_t tag_count;
    uint32_t resource;
    uint32_t element;
    float depth;
    int64_t requested_cells;
    khaoz_tiles_text_range rule;
    khaoz_tiles_text_range piece;
    khaoz_tiles_text_range mesh_ref;
    khaoz_tiles_region_coord region;
    uint32_t reserved;
    khaoz_tiles_clearance_object subject;
    khaoz_tiles_clearance_object obstacle;
} khaoz_tiles_clearance_issue;

/* What ended a check early. The managed caller turns a singular obstacle into an ArgumentException. */
/* A mesh with too many samples is a limit of the check. */
enum khaoz_tiles_clearance_fatal {
    KHAOZ_TILES_CLEARANCE_FATAL_NONE = 0,
    KHAOZ_TILES_CLEARANCE_FATAL_PLACEMENT = 1,
    KHAOZ_TILES_CLEARANCE_FATAL_SINGULAR_OBSTACLE = 2,
    KHAOZ_TILES_CLEARANCE_FATAL_TOO_MANY_SAMPLES = 3
};

/* A placement and a singular obstacle name their object by the region that lists it, its slot there, its id and its */
/* plane. The outcome is what the placement met. Too many samples name the ordinal of the mesh alone. */
typedef struct khaoz_tiles_clearance_failure {
    int64_t object_id;
    khaoz_tiles_region_coord region;
    uint32_t slot;
    int32_t plane;
    uint32_t resource;
    uint8_t kind;
    uint8_t reserved[3];
    khaoz_tiles_product_outcome outcome;
} khaoz_tiles_clearance_failure;

/* The text capacity counts bytes. */
typedef struct khaoz_tiles_clearance_issue_buffers {
    khaoz_tiles_clearance_issue* rows;
    khaoz_tiles_text_range* tags;
    uint8_t* text;
    uint32_t row_capacity;
    uint32_t tag_capacity;
    uint32_t text_capacity;
    uint32_t reserved;
} khaoz_tiles_clearance_issue_buffers;

/* A result with a failure has no issue, so all six counts are zero. */
typedef struct khaoz_tiles_clearance_issue_counts {
    uint32_t rows_written;
    uint32_t rows_required;
    uint32_t tags_written;
    uint32_t tags_required;
    uint32_t text_written;
    uint32_t text_required;
    khaoz_tiles_clearance_failure failure;
} khaoz_tiles_clearance_issue_counts;

/* Append decoded UTF-8 in ordinal order. A failed append requires another begin, including for an empty set. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_begin_catalog(khaoz_worldstore_token document, uint32_t source_count,
                                                            khaoz_tiles_publication_info* info,
                                                            khaoz_tiles_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_load_catalog_source(khaoz_worldstore_token document, uint32_t ordinal,
                                                                  const khaoz_tiles_catalog_source* source,
                                                                  khaoz_tiles_publication_info* info,
                                                                  khaoz_tiles_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_finish_catalog(khaoz_worldstore_token document,
                                                             khaoz_tiles_publication_info* info,
                                                             khaoz_tiles_refusal* refusal);
/* Concatenate materials (including the frame count) and archetypes for one catalog row stream. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_copy_catalog(khaoz_worldstore_token lease,
                                                           const khaoz_tiles_read_context* context,
                                                           khaoz_tiles_catalog_buffers* buffers,
                                                           khaoz_tiles_catalog_counts* counts,
                                                           khaoz_tiles_refusal* refusal);

/* A fresh document accepts decoded manifest UTF-8. Regions use raw file bytes and the indexed hash. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_read_manifest(khaoz_worldstore_token document,
                                                            const khaoz_tiles_manifest_desc* desc,
                                                            khaoz_tiles_publication_info* info,
                                                            khaoz_tiles_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_read_original_region(khaoz_worldstore_token document,
                                                                   const khaoz_tiles_region_input* input,
                                                                   khaoz_tiles_publication_info* info,
                                                                   khaoz_tiles_refusal* refusal);
/* Disjoint buffers receive complete row streams only. A short span reports all required sizes without writes. */
/* Loaded flags correspond to known region slots in manifest order. A verified hash is 64 lowercase ASCII bytes. */
/* Handed-over versions list known regions by block key, then loaded regions in arrival order with null hashes. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_copy_manifest(khaoz_worldstore_token lease,
                                                            khaoz_tiles_manifest_buffers* buffers,
                                                            khaoz_tiles_manifest_counts* counts,
                                                            khaoz_tiles_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_read_region(khaoz_worldstore_token lease, khaoz_tiles_region_coord key,
                                                          khaoz_tiles_region_buffers* buffers,
                                                          khaoz_tiles_region_counts* counts,
                                                          khaoz_tiles_refusal* refusal);

/* Makes a block with a copy of what it is given, and one share of it. A layer has values, or null for zeros, and no */
/* texts. Rows have at least one row, and their texts follow the last row at once. Rows are checked here and never */
/* again: a place outside the texts, a run of tags that ends elsewhere or a size past 32 bits is */
/* KHAOZ_ERROR_INVALID_ARGUMENT. A layer may be written through data until a prepared version names its token. */
/* Row blocks are immutable. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_block_create(uint32_t kind, uint32_t count, const void* values,
                                                           const uint16_t* texts, uint32_t text_units,
                                                           khaoz_worldstore_token* block, void** data);
/* Release each token once, on any thread. The versions that hold the block keep it. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_block_release(khaoz_worldstore_token block);
/* Counts the living blocks of the process, their bytes and their holders. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_block_usage(khaoz_tiles_layer_counts* counts);

/* Prepares a hidden version and returns its lease. The version shares the caller's blocks. */
/* On STALE_BASE, info names the newest version. A refusal leaves the document and input tokens intact. */
/* The binding in info is the generation of the catalog block, or zero without one. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_prepare_version(khaoz_worldstore_token document,
                                                              const khaoz_tiles_handover* handover,
                                                              khaoz_tiles_publication_info* info,
                                                              khaoz_worldstore_lease_info* lease,
                                                              khaoz_tiles_refusal* refusal);
/* Shows the newest hand-over version from a live lease of this document. Already shown succeeds without changing it. */
/* A refusal says STALE_BASE for an older or an abandoned version, WRONG_LINEAGE for a lease of another document and */
/* WRONG_FAMILY for a version that was not handed over. */
/* If the prepared lease was released before publishing, abandon the hidden versions. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_publish_version(khaoz_worldstore_token document,
                                                              khaoz_worldstore_token lease,
                                                              khaoz_tiles_refusal* refusal);
/* Forgets hidden versions and describes the shown one. Held leases stay valid. A fresh document reports zeros. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_abandon_versions(khaoz_worldstore_token document,
                                                               khaoz_tiles_publication_info* shown);

/* Field operations select one plane and a six-bit layer mask, with independent object and marker flags. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_check_admission(khaoz_worldstore_token lease,
                                                              const khaoz_tiles_requirement* requirement,
                                                              khaoz_tiles_admission_result* result,
                                                              khaoz_tiles_refusal* refusal);

/* A region of a live map. A KHAOZ_TILES_BLOCK_SHORTS holds plane_count times 4096 flags by plane, then Z, then X. */
/* Block zero takes the region out. */
typedef struct khaoz_tiles_map_region_block {
    khaoz_tiles_region_coord key;
    khaoz_worldstore_token block;
} khaoz_tiles_map_region_block;

/* Whether a body can stand on the tile, or take one step from it. The tile is the lowest x and z of the body. */
enum khaoz_tiles_move_kind { KHAOZ_TILES_MOVE_STAND = 0, KHAOZ_TILES_MOVE_STEP = 1 };
typedef struct khaoz_tiles_move_question {
    khaoz_tiles_tile_coord tile;
    int32_t size;
    uint8_t kind;
    uint8_t direction;
    uint8_t reserved[2];
} khaoz_tiles_move_question;

/* One search of a batch. Its goals are goal_count tiles of the batch's goal list, from first_goal on. A single one */
/* has one goal. The planes on the start and the goals are ignored. */
typedef struct khaoz_tiles_path_question {
    khaoz_tiles_tile_coord start;
    int32_t plane;
    uint32_t first_goal;
    uint32_t goal_count;
    int32_t agent_size;
    int32_t radius;
    uint8_t mode;
    uint8_t reserved[7];
} khaoz_tiles_path_question;

/* The answer to one search. An argument that the search refuses leaves an outcome and no steps, and the other */
/* searches of the batch still run. The steps lie in the step buffer of the batch from first_step on, in walk order */
/* and without the start. */
typedef struct khaoz_tiles_path_answer {
    khaoz_tiles_product_outcome outcome;
    int64_t expanded_cells;
    uint32_t first_step;
    uint32_t step_count;
    int32_t goal_index;
    uint32_t searches;
    uint8_t reached;
    uint8_t reserved[7];
} khaoz_tiles_path_answer;

/* Scratch that the caller lends to one call at a time. The first clean_cells distances are -1 on entry and exit. */
/* A caller with uninitialized distances passes zero. */
typedef struct khaoz_tiles_path_scratch {
    int32_t* distances;
    uint8_t* parents;
    int32_t* queue;
    int32_t* goal_cells;
    uint32_t cell_capacity;
    uint32_t goal_capacity;
    uint32_t clean_cells;
    uint32_t reserved;
} khaoz_tiles_path_scratch;

typedef struct khaoz_tiles_path_batch {
    uint32_t byte_size;
    uint32_t abi_version;
    const khaoz_tiles_path_question* questions;
    const khaoz_tiles_tile_coord* goals;
    khaoz_tiles_path_answer* answers;
    khaoz_tiles_tile_coord* steps;
    khaoz_tiles_path_scratch scratch;
    uint32_t question_count;
    uint32_t goal_count;
    uint32_t step_capacity;
    uint32_t reserved;
} khaoz_tiles_path_batch;

/* What the batch needs: cells in each window array, goal cells, and steps (zero if scratch was short). */
typedef struct khaoz_tiles_path_needs {
    uint32_t cells;
    uint32_t goals;
    uint32_t steps;
} khaoz_tiles_path_needs;

/* Reach around a footprint. ANCHORS lists the tiles to act on it from, CONTAINS asks about from alone and builds no */
/* list, and NEAREST walks to the nearest anchor. The policy bits are those of TileInteractionReachPolicy. */
enum khaoz_tiles_reach_kind {
    KHAOZ_TILES_REACH_ANCHORS = 0,
    KHAOZ_TILES_REACH_CONTAINS = 1,
    KHAOZ_TILES_REACH_NEAREST = 2
};
/* The footprint covers x up to x plus width, and z up to z plus height. The radius is that of NEAREST. */
typedef struct khaoz_tiles_reach_question {
    khaoz_tiles_tile_coord from;
    int32_t x;
    int32_t z;
    int32_t width;
    int32_t height;
    int32_t plane;
    int32_t agent_size;
    int32_t radius;
    uint8_t kind;
    uint8_t policy;
    uint8_t reserved[2];
} khaoz_tiles_reach_question;

/* The anchor buffer and the goal cells of the scratch hold one element for each anchor. */
typedef struct khaoz_tiles_reach_call {
    uint32_t byte_size;
    uint32_t abi_version;
    khaoz_tiles_reach_question question;
    uint32_t reserved;
    khaoz_tiles_tile_coord* anchors;
    khaoz_tiles_tile_coord* steps;
    khaoz_tiles_path_scratch scratch;
    uint32_t anchor_capacity;
    uint32_t step_capacity;
} khaoz_tiles_reach_call;

/* Found is the answer of CONTAINS, and for NEAREST that the walk ends on the anchor. A footprint whose far edge does */
/* not fit 32 bits only sets far_edge, once the question gets as far as its tiles. */
typedef struct khaoz_tiles_reach_answer {
    khaoz_tiles_product_outcome outcome;
    int64_t expanded_cells;
    khaoz_tiles_tile_coord anchor;
    uint32_t anchor_count;
    uint32_t step_count;
    uint32_t searches;
    uint8_t found;
    uint8_t far_edge;
    uint8_t reserved[6];
} khaoz_tiles_reach_answer;

/* A live map of its own. The view belongs to the map, and a call with a released view is not detected. The flag */
/* memory of a region belongs to its block, so whoever holds a share of the block can still read it after a removal */
/* and after the release of the map. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_map_create(int32_t plane_count, khaoz_worldstore_token* map,
                                                         const void** view);
/* Release the map only after every call with its view has returned, on every thread. A call that has begun is not */
/* safe from a release, because it checks its rows before it holds the map. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_map_release(khaoz_worldstore_token map);
/* Applies all rows in order or none. Waits for active searches. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_map_set_regions(khaoz_worldstore_token map,
                                                              const khaoz_tiles_map_region_block* regions,
                                                              uint32_t count);
/* Writes 1 or 0 for each question. A bad size, kind or direction refuses the call before the first answer. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_map_can_move(const void* view, const khaoz_tiles_move_question* questions,
                                                           uint32_t count, uint8_t* answers);
/* Runs the searches in order on one hold of the map. Short scratch or a short step buffer reports all needs, and */
/* then no answer counts. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_find_paths(const void* view, khaoz_tiles_path_batch* batch,
                                                         khaoz_tiles_path_needs* needs);
/* Short buffers report all needs, and then the answer does not count. The needs count anchors as goals. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_find_reach(const void* view, khaoz_tiles_reach_call* call,
                                                         khaoz_tiles_reach_answer* answer,
                                                         khaoz_tiles_path_needs* needs);

/* A collision flag map is a document of its own family. Lineage and base are zero for its first patch. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_patch_collision_map(khaoz_worldstore_token document,
                                                                  const khaoz_tiles_map_patch* patch,
                                                                  khaoz_tiles_publication_info* info,
                                                                  khaoz_tiles_refusal* refusal);
/* Copies the keys in map order and the flags of each region in that order. A map context has binding zero. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_read_map(khaoz_worldstore_token lease,
                                                       const khaoz_tiles_read_context* context,
                                                       const khaoz_tiles_map_buffers* buffers,
                                                       khaoz_tiles_map_counts* counts, khaoz_tiles_refusal* refusal);
/* Whether a body of size by size tiles can stand with its lowest x and z on the tile. A tile outside the map is */
/* blocked. The result is 0 or 1. A size below 1 leaves an outcome and a clear result. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_can_stand(khaoz_worldstore_token lease,
                                                        const khaoz_tiles_read_context* context,
                                                        khaoz_tiles_tile_coord tile, int32_t size, uint8_t* result,
                                                        khaoz_tiles_product_outcome* outcome,
                                                        khaoz_tiles_refusal* refusal);
/* Whether that body can take one step. A direction outside khaoz_tiles_direction also leaves an outcome, but a bad */
/* size is reported first. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_can_step(khaoz_worldstore_token lease,
                                                       const khaoz_tiles_read_context* context,
                                                       khaoz_tiles_tile_coord tile, uint8_t direction, int32_t size,
                                                       uint8_t* result, khaoz_tiles_product_outcome* outcome,
                                                       khaoz_tiles_refusal* refusal);

/* Searches a square window around the start on one flag map lease. A bad radius, window or size leaves an outcome, */
/* and a bad radius or window does so before any goal is read. Short scratch reports all four required counts. Both */
/* leave the workspace and its arrays as they were, as a refusal does. A completed search has a new id, which makes */
/* every earlier result of the workspace stale. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_find_path(
    khaoz_worldstore_token lease, const khaoz_tiles_read_context* context, const khaoz_tiles_path_request* request,
    khaoz_tiles_path_workspace* workspace, khaoz_tiles_path_requirements* required, khaoz_tiles_path_result* result,
    khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);
/* Copies the steps of the last search in walk order, without the start. Only the path record of the result counts. A */
/* result of another search is stale. A record that differs from the active one and a damaged chain are invalid. A */
/* short buffer reports the required count. Every step is checked before the first one is written. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_read_path(const khaoz_tiles_path_workspace* workspace,
                                                        const khaoz_tiles_path_result* result,
                                                        const khaoz_tiles_path_buffers* buffers,
                                                        khaoz_tiles_path_counts* counts, khaoz_tiles_refusal* refusal);

/* Supply one casing pair per unloaded key for world and combined, none for catalogs. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_read_identity(khaoz_worldstore_token lease,
                                                            const khaoz_tiles_read_context* context, uint32_t kind,
                                                            const khaoz_tiles_hash_case* unloaded, uint32_t count,
                                                            khaoz_tiles_digest256* digest,
                                                            khaoz_tiles_refusal* refusal);

/* Product reads need one complete publication. A refusal or an outcome leaves the result clear. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_read_corner(
    khaoz_worldstore_token lease, const khaoz_tiles_read_context* context, khaoz_tiles_tile_coord tile, uint8_t mode,
    khaoz_tiles_corner_result* result, khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);
/* Interpolates four legacy corners. A corner that fails leaves an outcome and no height. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_sample_bilinear(
    khaoz_worldstore_token lease, const khaoz_tiles_read_context* context, const khaoz_tiles_height_request* request,
    khaoz_tiles_height_result* result, khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);
/* The lowest legacy corner of the range in centimetres, and how many of its corners a resident region supplies. */
/* An empty range answers 32767 and 0 on any plane. A corner that fails leaves an outcome with both values zero. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_lowest_corner(khaoz_worldstore_token lease,
                                                            const khaoz_tiles_read_context* context,
                                                            const khaoz_tiles_corner_range* range, int16_t* lowest,
                                                            int64_t* corners_read, khaoz_tiles_product_outcome* outcome,
                                                            khaoz_tiles_refusal* refusal);
/* The height of the triangle drawn under the point. A plane outside the document, a point outside the signed tile */
/* range and a tile that draws nothing are misses without an outcome. A read that fails leaves an outcome. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_sample_ground(
    khaoz_worldstore_token lease, const khaoz_tiles_read_context* context, const khaoz_tiles_height_request* request,
    khaoz_tiles_height_result* result, khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_is_drawable(khaoz_worldstore_token lease,
                                                          const khaoz_tiles_read_context* context,
                                                          khaoz_tiles_tile_coord tile, uint8_t* drawable,
                                                          khaoz_tiles_product_outcome* outcome,
                                                          khaoz_tiles_refusal* refusal);
/* A cell has at most four triangles. A short buffer reports the required count and leaves the cell clear. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_describe_cell(
    khaoz_worldstore_token lease, const khaoz_tiles_read_context* context, const khaoz_tiles_cell_request* request,
    khaoz_tiles_cell_desc* cell, const khaoz_tiles_triangle_buffers* buffers, khaoz_tiles_triangle_counts* counts,
    khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);
/* Metres from the origin tile's southwest corner, with absolute height and north on negative Z. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_lattice_position(
    khaoz_worldstore_token lease, const khaoz_tiles_read_context* context, const khaoz_tiles_lattice_request* request,
    khaoz_tiles_vec3* position, khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);
/* Three positions per triangle, counterclockwise seen from above, in metres from the region's southwest corner. */
/* Indices run from zero. A short array reports both required counts and leaves both arrays as they are. */
/* A region that is missing or draws nothing has both counts zero. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_read_ground_mesh(
    khaoz_worldstore_token lease, const khaoz_tiles_read_context* context, khaoz_tiles_region_coord region,
    int32_t plane, const khaoz_tiles_mesh_buffers* buffers, khaoz_tiles_mesh_counts* counts,
    khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);
/* The first ground along a ray, from either side and on NoDraw tiles too. A miss leaves a clear hit without an */
/* outcome. Tiles are read in ray order until one is hit, so a plane outside the document leaves an outcome only once */
/* the ray reads a tile. A zero direction and a negative or NaN limit read none. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_raycast_ground(
    khaoz_worldstore_token lease, const khaoz_tiles_read_context* context, const khaoz_tiles_ray_request* request,
    khaoz_tiles_ray_hit* hit, khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);

/* The yaw that an instance rotation and an archetype's offset give. It reads no document, so refusal stays clear. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_yaw_radians(const khaoz_tiles_yaw_desc* desc, float* radians,
                                                          khaoz_tiles_refusal* refusal);
/* Places one mesh on the ground under the centre of its rotated footprint. An attached slot whose region is not */
/* resident or whose archetype does not resolve leaves no outcome. The row then names the slot, and the object when */
/* there is one, with resolved 0. A slot past the end of the list and a failed height leave an outcome. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_place_object(
    khaoz_worldstore_token lease, const khaoz_tiles_read_context* context, const khaoz_tiles_placement_desc* desc,
    khaoz_tiles_placement_row* row, khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);
/* The walk surfaces of the objects that a region lists on one plane, null surface slots included, ascending by */
/* object slot and then surface slot. An object whose archetype does not resolve or has no surface has no row. The */
/* text holds the archetype keys. A short array reports both required counts and leaves both arrays as they are. */
/* Both are counted before a row is built. A count past 2^32 - 1 is KHAOZ_ERROR_UNSUPPORTED with clear counts, unless */
/* an outcome comes before it. A region that is not resident, a plane outside the document and a catalog without a */
/* surface have both counts zero and read no object. Otherwise a height under a valid surface that cannot be read */
/* leaves an outcome. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_read_walk_rows(
    khaoz_worldstore_token lease, const khaoz_tiles_read_context* context, khaoz_tiles_region_coord region,
    int32_t plane, const khaoz_tiles_walk_buffers* buffers, khaoz_tiles_walk_counts* counts,
    khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);
/* The highest walk surface over the point, below the terrain or not. Without one, on a plane outside the document */
/* and 2^28 tiles from the origin or farther it is a miss without an outcome. A height that cannot be read under a */
/* surface over the point leaves an outcome. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_sample_walk_surface(
    khaoz_worldstore_token lease, const khaoz_tiles_read_context* context, const khaoz_tiles_height_request* request,
    khaoz_tiles_height_result* result, khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);
/* The nearest walk surface that the ray lands on from above. A miss leaves a clear hit without an outcome. A plane */
/* outside the document, a level or rising ray, a direction shorter than 1e-6, a negative or NaN limit and values */
/* without a finite length or place always miss. A height that cannot be read under an object near the ray leaves an */
/* outcome, whether the ray lands on it or not. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_raycast_walk_surface(
    khaoz_worldstore_token lease, const khaoz_tiles_read_context* context, const khaoz_tiles_ray_request* request,
    khaoz_tiles_ray_hit* hit, khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);

/* Places one collision box on the ground under its object. A null slot, bounds out of order, a yaw that is not */
/* finite and a box that a float cannot hold are misses without an outcome, and so are a region that is not resident */
/* and an archetype that does not resolve. The archetype may be a roof or of any collision kind. An empty object */
/* slot, a slot past the end of either list and a height that cannot be read leave an outcome. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_place_box(
    khaoz_worldstore_token lease, const khaoz_tiles_read_context* context, const khaoz_tiles_box_request* request,
    khaoz_tiles_placed_box* box, khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);
/* The boxes of the objects that a region lists on one plane, for solid and diagonal archetypes that are no roof. */
/* They ascend by object slot and then box slot. A box that would be a miss has no row, and the others keep their */
/* slots. A region that is not resident has no box. A height that cannot be read leaves an outcome. A short array */
/* reports the required count and stays as it is. The boxes are counted before a row is built. */
/* A count past 2^32 - 1 is KHAOZ_ERROR_UNSUPPORTED with clear counts, unless an outcome comes before it. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_read_placed_boxes(
    khaoz_worldstore_token lease, const khaoz_tiles_read_context* context, khaoz_tiles_region_coord region,
    int32_t plane, const khaoz_tiles_box_buffers* buffers, khaoz_tiles_box_counts* counts,
    khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);

/* The authored collision boxes and the walk decks that physics installs for the objects of one region and plane, in */
/* two arrays. Both ascend by the Z, X and id of the object, then by its slot and the part slot. A slot that places */
/* nothing has no row, and neither has the fallback collider of a solid without boxes. All boxes are placed before */
/* the first deck, so the outcome of a height that cannot be read can belong to a later object. */
/* A region that is not resident has no row. A short array reports both required counts and leaves both arrays as */
/* they are. Both are counted before a row is built. A count past 2^32 - 1 is KHAOZ_ERROR_UNSUPPORTED with clear */
/* counts, unless an outcome comes before it. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_read_physics_rows(
    khaoz_worldstore_token lease, const khaoz_tiles_read_context* context, khaoz_tiles_region_coord region,
    int32_t plane, float thickness, const khaoz_tiles_authored_buffers* buffers, khaoz_tiles_authored_counts* counts,
    khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);

/* Cuts a mask into disjoint rectangles in mask cells, without a document. The mode is a khaoz_tiles_mask_mode. The */
/* rows are scanned by z, then x. A run of covered cells extends the rectangle that ends in the row before it with */
/* the same x and width, and any other run opens a new one. Rectangle mode keeps the order in which they open and has */
/* no bodies. Component mode groups them by body, joined through the four sides of a cell. The bodies are ordered by */
/* the first cell that the scan meets, and none has a surface. A short array reports both required counts and leaves */
/* both arrays as they are. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_water_mask_rectangles(const khaoz_tiles_mask_desc* mask, uint8_t mode,
                                                                    const khaoz_tiles_water_buffers* buffers,
                                                                    khaoz_tiles_water_counts* counts,
                                                                    khaoz_tiles_refusal* refusal);

/* Whether a tile draws and its underlay names a water material. The underlay is the key of the material, whatever id */
/* its row holds, and a key without a material is no water. An overlay plays no part. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_is_water(khaoz_worldstore_token lease,
                                                       const khaoz_tiles_read_context* context,
                                                       khaoz_tiles_tile_coord tile, uint8_t* water,
                                                       khaoz_tiles_product_outcome* outcome,
                                                       khaoz_tiles_refusal* refusal);
/* The water of one region and plane as rectangles of world tiles, grouped by body and ordered as in component mode. */
/* Bodies end at the edges of the region. The surface of each lies 2 cm under the highest corner that its rectangles */
/* touch, far edges included, so a neighbour that loads or unloads can move it. All tiles are read before the first */
/* corner, and one that cannot be read leaves an outcome. A region that is not resident or holds no water has both */
/* counts zero. A short array reports both required counts and leaves both arrays as they are. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_read_water(
    khaoz_worldstore_token lease, const khaoz_tiles_read_context* context, khaoz_tiles_region_coord region,
    int32_t plane, const khaoz_tiles_water_buffers* buffers, khaoz_tiles_water_counts* counts,
    khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);

/* Bakes the ground of every resident region, then every object, with the exact catalog of the context. The result is */
/* a handle that needs neither the lease nor the document. It is zero after a refusal, an outcome or an error. */
/* An incremental request copies its prior flag map and bakes the dirty rectangle, grown by one tile, on one plane of */
/* the copy. It first drops the stored regions there that the world lacks and adds the missing resident ones with */
/* ground on every plane. The world is admitted before the map, so a refusal of both names the world's reason. Only */
/* an empty rectangle allows different plane counts. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_bake_collision(
    khaoz_worldstore_token lease, const khaoz_tiles_read_context* context, const khaoz_tiles_collision_request* request,
    khaoz_worldstore_token* result, khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);
/* Copies the regions in map order, their flags and the operations in the order they were made. A short array reports */
/* every required count and leaves all three arrays as they are. A region that a rebake adds takes the slot of */
/* one that it removed, or the end. Only the operations give its place in a live map that already had a free slot. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_read_collision(khaoz_worldstore_token result,
                                                             const khaoz_tiles_collision_buffers* buffers,
                                                             khaoz_tiles_collision_counts* counts,
                                                             khaoz_tiles_refusal* refusal);
/* Release each result once. A read that has already found the result still finishes. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_release_collision(khaoz_worldstore_token result);

/* Fixes what a clearance check reads before its first mesh: the settings, the rules, the objects that take part and */
/* the meshes to acquire. The plan is a handle that needs neither the lease nor the document, so no later edit */
/* reaches it. It is zero after a refusal, an outcome or an error. Settings without a rule give an empty plan and */
/* read no object. Otherwise the first object that the scan cannot take decides. An object without */
/* the waiver tag whose archetype has a null id is KHAOZ_ERROR_UNSUPPORTED, because no outcome stands */
/* for an archetype without an id. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_prepare_clearance(khaoz_worldstore_token lease,
                                                                const khaoz_tiles_read_context* context,
                                                                khaoz_worldstore_token* plan,
                                                                khaoz_tiles_product_outcome* outcome,
                                                                khaoz_tiles_refusal* refusal);
/* Copies the meshes in the order in which a check asks for them, each reference once. A short array reports */
/* both required counts and leaves both arrays as they are. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_read_clearance_inputs(khaoz_worldstore_token plan,
                                                                    const khaoz_tiles_clearance_input_buffers* buffers,
                                                                    khaoz_tiles_clearance_input_counts* counts,
                                                                    khaoz_tiles_refusal* refusal);
/* Release each plan once. A call that has already found the plan still finishes. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_release_clearance_plan(khaoz_worldstore_token plan);
/* Runs the rules of a plan on one descriptor for each of its meshes, in the order in which */
/* khaoz_tiles_read_clearance_inputs lists them. Another number of descriptors, an ordinal that is not the place of */
/* its descriptor, counts that do not fit the outcome, a fact other than 0 or 1 and a reserved byte that is not zero */
/* are KHAOZ_ERROR_INVALID_ARGUMENT. KHAOZ_ERROR_UNSUPPORTED stands for a descriptor of another version, for settings */
/* with a cell size outside 0.02 to 1, which no settings can hold, for a result with more than 2^32 - 1 */
/* issues, tags or bytes of text, and for a used-up range of handles. */
/* The geometry is read during the call only. The result is a handle that needs neither the plan nor the geometry, */
/* and it is zero after an error. An object without readable ground, a singular obstacle and a mesh with too many */
/* samples do not fail the call. The result carries them in its counts. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_check_clearance(khaoz_worldstore_token plan,
                                                              const khaoz_tiles_clearance_math* math,
                                                              const khaoz_tiles_clearance_mesh_desc* meshes,
                                                              uint32_t mesh_count, khaoz_worldstore_token* result,
                                                              khaoz_tiles_refusal* refusal);
/* Copies the issues in this order: the missing sides by rule with the subject first, the meshes by archetype id, and */
/* the overlaps by rule, subject id and obstacle id. A short array reports every required count and leaves all three */
/* arrays as they are. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_read_clearance_issues(khaoz_worldstore_token result,
                                                                    const khaoz_tiles_clearance_issue_buffers* buffers,
                                                                    khaoz_tiles_clearance_issue_counts* counts,
                                                                    khaoz_tiles_refusal* refusal);
/* Release each result once. A read that has already found the result still finishes. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_release_clearance_result(khaoz_worldstore_token result);

/* Hashes exactly count bytes of borrowed input. A disjoint digest is cleared on a transport error. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_hash_bytes(const khaoz_tiles_byte_view* input,
                                                         khaoz_tiles_digest256* digest);

/* A null/zero probe and any short buffer report required bytes with no destination writes. */
/* The destination and required count must occupy disjoint storage. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_read_refusal(khaoz_worldstore_token detail, uint8_t* dst,
                                                           uint32_t capacity, uint32_t* required);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_release_refusal(khaoz_worldstore_token detail);

typedef struct khaoz_tiles_file_path {
    uint32_t byte_size;
    uint32_t abi_version;
    khaoz_tiles_text_view path;
} khaoz_tiles_file_path;

enum khaoz_tiles_file_inner_cause {
    KHAOZ_TILES_INNER_FILE_NOT_FOUND = 7,
    KHAOZ_TILES_INNER_DIRECTORY_NOT_FOUND = 8,
    KHAOZ_TILES_INNER_ACCESS_DENIED = 9,
    KHAOZ_TILES_INNER_IO = 10,
    KHAOZ_TILES_INNER_END_OF_STREAM = 11
};

typedef struct khaoz_tiles_folder_id {
    uint64_t volume;
    uint64_t file_id_low;
    uint64_t file_id_high;
} khaoz_tiles_folder_id;

typedef struct khaoz_tiles_file_revision {
    khaoz_tiles_digest256 digest;
    uint32_t state;
    uint32_t reserved;
} khaoz_tiles_file_revision;

enum khaoz_tiles_file_revision_state {
    KHAOZ_TILES_REVISION_ABSENT = 0,
    KHAOZ_TILES_REVISION_PRESENT = 1,
    KHAOZ_TILES_REVISION_UNREADABLE = 2
};

typedef struct khaoz_tiles_file_world_info {
    khaoz_tiles_folder_id folder;
    khaoz_tiles_file_revision revision;
    uint32_t region_count;
    int32_t plane_count;
} khaoz_tiles_file_world_info;

enum khaoz_tiles_file_data_kind {
    KHAOZ_TILES_FILE_MANIFEST_BYTES = 1,
    KHAOZ_TILES_FILE_MANIFEST_ROWS = 2,
    KHAOZ_TILES_FILE_REGION_BYTES = 3,
    KHAOZ_TILES_FILE_PREFAB_ROWS = 4,
    KHAOZ_TILES_FILE_CATALOG_ROWS = 5,
    KHAOZ_TILES_FILE_SAVE_RECEIPT = 6
};

typedef struct khaoz_tiles_shared_block {
    khaoz_worldstore_token block;
    const void* address;
    uint32_t kind;
    uint32_t slots;
    uint32_t text_units;
    uint32_t reserved;
} khaoz_tiles_shared_block;

typedef struct khaoz_tiles_map_baked_region {
    khaoz_tiles_region_coord key;
    khaoz_tiles_shared_block flags;
} khaoz_tiles_map_baked_region;

typedef struct khaoz_tiles_map_bake_counts {
    int32_t plane_count;
    uint32_t regions;
} khaoz_tiles_map_bake_counts;

/* Bakes the region blocks of a live map, in world order. Each block is released with khaoz_tiles_block_release. */
/* The flags of one block have to fit 32 bits, not those of all of them. */
/* Ground rows are optional. If present, there are 64 masks per plane, in world order and then plane order. */
/* A short region buffer reports the required count and receives no shares. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_map_bake(
    khaoz_worldstore_token lease, const khaoz_tiles_read_context* context, const uint64_t* ground_rows,
    uint32_t row_count, khaoz_tiles_map_baked_region* regions, uint32_t region_capacity,
    khaoz_tiles_map_bake_counts* counts, khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);

typedef struct khaoz_tiles_map_rebake_area {
    khaoz_tiles_tile_rect rect;
    int32_t plane;
} khaoz_tiles_map_rebake_area;

typedef struct khaoz_tiles_map_bake_edit {
    khaoz_worldstore_token token;
    const khaoz_tiles_map_baked_region* regions;
    const khaoz_tiles_region_coord* changed;
    uint32_t region_count;
    uint32_t changed_count;
} khaoz_tiles_map_bake_edit;

/* Stages a rebake without changing stored regions or flags. A refusal or failure leaves the map alone. */
/* The caller is the only writer and must make no map writes between staging and the first exchange. */
/* Both reply arrays are borrowed until release. A region row with an empty block removes that region. */
/* Each nonempty block is a share the caller releases with khaoz_tiles_block_release. */
/* A rebake that changes nothing returns a zero edit. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_map_rebake(
    khaoz_worldstore_token lease, const khaoz_tiles_read_context* context, khaoz_worldstore_token map,
    const khaoz_tiles_map_rebake_area* areas, uint32_t count, khaoz_tiles_map_bake_edit* edit,
    khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);

/* The first exchange publishes. The second restores and the third is refused. */
/* Later published edits must be restored in reverse order before restoring an earlier one. */
/* An intervening table write or an out-of-order exchange is refused without changing the map. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_map_exchange_bake(khaoz_worldstore_token edit);

/* Releases an edit in any state without changing the map. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_map_release_bake(khaoz_worldstore_token edit);

typedef struct khaoz_tiles_shared_plane {
    khaoz_tiles_shared_block layers[6];
} khaoz_tiles_shared_plane;

typedef struct khaoz_tiles_shared_region {
    uint32_t plane_count;
    uint32_t reserved;
    khaoz_tiles_shared_block objects;
    khaoz_tiles_shared_block markers;
} khaoz_tiles_shared_region;

enum khaoz_tiles_save_flags {
    KHAOZ_TILES_SAVE_FORCE = 1,
    KHAOZ_TILES_SAVE_REPLACE = 2,
    KHAOZ_TILES_SAVE_CREATE = 4,
    KHAOZ_TILES_SAVE_HOME = 8,
    KHAOZ_TILES_SAVE_BASELINE_KNOWN = 16,
    KHAOZ_TILES_SAVE_UNCERTAIN_KNOWN = 32
};

typedef struct khaoz_tiles_save_version_input {
    uint32_t byte_size;
    uint32_t abi_version;
    khaoz_worldstore_token lease;
    uint64_t expected_lineage;
    khaoz_tiles_file_revision baseline;
    khaoz_tiles_file_revision uncertain;
    khaoz_worldstore_token baseline_world;
    khaoz_worldstore_token uncertain_world;
    const khaoz_tiles_region_coord* changed;
    uint32_t changed_count;
    uint32_t flags;
} khaoz_tiles_save_version_input;

typedef struct khaoz_tiles_save_prepared {
    khaoz_worldstore_token plan;
    khaoz_worldstore_token next_world;
    khaoz_worldstore_token previous_world;
    khaoz_tiles_file_revision next_revision;
    khaoz_tiles_file_revision previous_revision;
} khaoz_tiles_save_prepared;

enum khaoz_tiles_save_outcome {
    KHAOZ_TILES_SAVE_REFUSED = 0,
    KHAOZ_TILES_SAVE_SAVED = 1,
    KHAOZ_TILES_SAVE_SAVED_WITH_LEFTOVERS = 2,
    KHAOZ_TILES_SAVE_UNCERTAIN = 3
};

typedef struct khaoz_tiles_save_reply {
    uint32_t outcome;
    uint32_t promoted;
    uint32_t removed;
    uint32_t leftover;
    khaoz_tiles_refusal refusal;
} khaoz_tiles_save_reply;

enum khaoz_tiles_finish_mode { KHAOZ_TILES_FINISH_REPAIR = 0, KHAOZ_TILES_FINISH_VERIFY = 1 };

/* Captures original bytes. A migration or a retry always uses a captured file token. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_capture_world(const khaoz_tiles_file_path* directory,
                                                            khaoz_worldstore_token* capture,
                                                            khaoz_tiles_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_open_world(khaoz_worldstore_token capture,
                                                         const khaoz_tiles_byte_view* migrated_utf8,
                                                         khaoz_worldstore_token* world,
                                                         khaoz_tiles_file_world_info* info,
                                                         khaoz_tiles_refusal* refusal);

/* An immutable token supplies complete data or the required count. No file is read by this call. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_file_data(khaoz_worldstore_token owner, uint32_t kind,
                                                        uint8_t* destination, uint32_t capacity, uint32_t* required);

KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_release_file(khaoz_worldstore_token token);

/* Acquires a nonwaiting save lease. Exclusive is zero on a drive without locks. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_lock_world(const khaoz_tiles_file_path* directory,
                                                         uint32_t create_directory,
                                                         khaoz_worldstore_token* locked_world,
                                                         khaoz_tiles_folder_id* folder, uint32_t* exclusive,
                                                         khaoz_tiles_refusal* refusal);

KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_plan_version_save(khaoz_worldstore_token locked_world,
                                                                const khaoz_tiles_save_version_input* input,
                                                                khaoz_tiles_save_prepared* prepared,
                                                                khaoz_tiles_refusal* refusal);

/* Commit spends the plan once. The caller releases the plan token after every outcome. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_commit_save(khaoz_worldstore_token plan, khaoz_tiles_save_reply* reply);

/* Repair completes provable work. Verify also refuses a world with missing or damaged files. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_finish_save(khaoz_worldstore_token locked_world, uint32_t mode,
                                                          khaoz_tiles_save_reply* reply);

/* Saves validated prefab rows through a fresh sibling file. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_save_prefab(const khaoz_tiles_file_path* path,
                                                          const khaoz_tiles_byte_view* rows,
                                                          khaoz_tiles_save_reply* reply);

/* Hashes the canonical region text from borrowed blocks. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_hash_region_blocks(const khaoz_tiles_region_blocks* region,
                                                                 khaoz_tiles_digest256* digest,
                                                                 khaoz_tiles_refusal* refusal);

KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_load_file_region(const khaoz_tiles_file_path* directory,
                                                               khaoz_tiles_region_coord key,
                                                               const khaoz_tiles_text_view* expected_hash,
                                                               int32_t live_plane_count, khaoz_worldstore_token* region,
                                                               uint32_t* used_staged, khaoz_tiles_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_read_region_file(const khaoz_tiles_file_path* directory,
                                                               khaoz_tiles_region_coord key,
                                                               const khaoz_tiles_text_view* expected_hash,
                                                               khaoz_worldstore_token* bytes, uint32_t* used_staged,
                                                               khaoz_tiles_refusal* refusal);

/* Each returned block is an independent share released with khaoz_tiles_block_release. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_share_region(khaoz_worldstore_token region,
                                                           khaoz_tiles_shared_plane* planes, uint32_t plane_capacity,
                                                           khaoz_tiles_shared_region* shared,
                                                           khaoz_tiles_refusal* refusal);

KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_open_prefab(const khaoz_tiles_file_path* path,
                                                          khaoz_worldstore_token* prefab, khaoz_tiles_refusal* refusal);

KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_open_catalog(const khaoz_tiles_file_path* path,
                                                           khaoz_worldstore_token* catalog,
                                                           khaoz_tiles_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_resolve_content_path(const khaoz_tiles_file_path* root,
                                                                   const khaoz_tiles_file_path* directory,
                                                                   const khaoz_tiles_text_view* reference,
                                                                   uint16_t* path, uint32_t capacity,
                                                                   uint32_t* required, khaoz_tiles_refusal* refusal);

/* Left and bottom are block indices. Each cell samples its block start plus stride / 2 in tiles. */
typedef struct khaoz_tiles_map_grid {
    int32_t left;
    int32_t bottom;
    int32_t stride;
    uint32_t width;
    uint32_t height;
} khaoz_tiles_map_grid;

typedef struct khaoz_tiles_map_cell {
    uint32_t material;
    float height;
    float water;
} khaoz_tiles_map_cell;

/* Holds the version and its lazily sampled water surfaces until release. Reads may overlap. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_open_map_surface(khaoz_worldstore_token lease,
                                                               const khaoz_tiles_read_context* context, int32_t plane,
                                                               khaoz_worldstore_token* surface,
                                                               khaoz_tiles_refusal* refusal);
/* South row first. Material UINT32_MAX is void. Void heights and dry water are NaN. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_read_map_surface(khaoz_worldstore_token surface,
                                                               khaoz_tiles_map_grid grid, khaoz_tiles_map_cell* cells,
                                                               uint32_t count, khaoz_tiles_product_outcome* outcome);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_release_map_surface(khaoz_worldstore_token surface);

/* Composes supplied hashes. A zero lease with null context omits foliage. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_hash_manifest_regions(
    khaoz_worldstore_token lease, const khaoz_tiles_read_context* context, float tile_size, int32_t plane_count,
    float plane_height, const khaoz_tiles_hash_case* regions, uint32_t count, khaoz_tiles_digest256* digest,
    khaoz_tiles_refusal* refusal);

typedef struct khaoz_tiles_height_point {
    float world_x;
    float world_z;
} khaoz_tiles_height_point;

/* Gameplay regions for one plane. Sort entries by signed rx, then signed rz. */
typedef struct khaoz_tiles_pick_region {
    khaoz_tiles_region_coord key;
    uint32_t has_ground_mesh;
} khaoz_tiles_pick_region;

typedef struct khaoz_tiles_pick_water {
    float center_x;
    float center_z;
    float surface_y;
    float half_extent_x;
    float half_extent_z;
} khaoz_tiles_pick_water;

/* The scene's current RGBA8 field and the float uniforms for its render origin. */
typedef struct khaoz_tiles_pick_cut {
    const uint8_t* texels;
    uint32_t texel_bytes;
    uint32_t cells;
    double origin_x;
    double origin_y;
    double origin_z;
    float window_x;
    float window_z;
    float inverse_cell_size;
    float base_y;
    float inverse_step_y;
} khaoz_tiles_pick_cut;

/* One archetype ID in the pick's UTF-16 buffer. */
typedef struct khaoz_tiles_pick_text_range {
    uint32_t first_unit;
    uint32_t unit_count;
} khaoz_tiles_pick_text_range;

/* The arrays are borrowed for one pick and can be filled before the ray is known. */
typedef struct khaoz_tiles_pick_inputs {
    uint32_t byte_size;
    uint32_t abi_version;
    const khaoz_tiles_pick_region* regions;
    const khaoz_tiles_pick_water* water;
    const khaoz_tiles_pick_cut* cut;
    const khaoz_tiles_pick_text_range* cut_archetypes;
    const uint16_t* cut_units;
    uint32_t region_count;
    uint32_t water_count;
    uint32_t cut_archetype_count;
    uint32_t cut_unit_count;
} khaoz_tiles_pick_inputs;

/* An admitted query view retains its version. A call with a released view is not detected. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_hold_query_view(khaoz_worldstore_token lease,
                                                              const khaoz_tiles_read_context* context, void** view,
                                                              khaoz_tiles_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_release_query_view(void* view);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_query_corner_cm(const void* view, khaoz_tiles_tile_coord tile,
                                                              int16_t* height, khaoz_tiles_product_outcome* outcome);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_query_corner(const void* view, khaoz_tiles_tile_coord tile, uint8_t mode,
                                                           khaoz_tiles_corner_result* result,
                                                           khaoz_tiles_product_outcome* outcome);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_query_lattice_height(const void* view, int32_t plane,
                                                                   khaoz_tiles_height_point point, float* height,
                                                                   khaoz_tiles_product_outcome* outcome);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_query_corners(const void* view, int32_t plane,
                                                            const khaoz_tiles_tile_rect* rectangle, int16_t* heights,
                                                            uint32_t capacity, khaoz_tiles_product_outcome* outcome);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_query_ground_ray(const void* view, const khaoz_tiles_ray_request* request,
                                                               khaoz_tiles_ray_hit* hit,
                                                               khaoz_tiles_product_outcome* outcome);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_query_lowest_corner(const void* view,
                                                                  const khaoz_tiles_corner_range* range,
                                                                  int16_t* height, int64_t* corners_read,
                                                                  khaoz_tiles_product_outcome* outcome);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_query_supplied_box(const void* view,
                                                                 const khaoz_tiles_box_request* request,
                                                                 const khaoz_tiles_corner_range* loaded,
                                                                 khaoz_tiles_placed_box* box,
                                                                 khaoz_tiles_product_outcome* outcome);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_query_walk_height(const void* view, int32_t plane,
                                                                khaoz_tiles_height_point point,
                                                                khaoz_tiles_height_result* height,
                                                                khaoz_tiles_product_outcome* outcome);

/* The object stands at the slot in the list of the region. Its id need not lead back to it. */
typedef struct khaoz_tiles_walk_candidate {
    khaoz_tiles_ray_hit hit;
    int64_t object_id;
    khaoz_tiles_region_coord region;
    uint32_t object_slot;
    uint32_t surface_slot;
} khaoz_tiles_walk_candidate;

KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_query_walk_ray(const void* view, const khaoz_tiles_ray_request* request,
                                                             khaoz_tiles_ray_hit* hit,
                                                             khaoz_tiles_product_outcome* outcome);
/* The candidates are nearest first. A short buffer receives only the required count. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_query_walk_hits(const void* view, const khaoz_tiles_ray_request* request,
                                                              khaoz_tiles_walk_candidate* candidates, uint32_t capacity,
                                                              uint32_t* required, khaoz_tiles_product_outcome* outcome);

enum khaoz_tiles_pick_kind { KHAOZ_TILES_PICK_SURFACE = 1, KHAOZ_TILES_PICK_OBJECTS = 2 };

/* The archetypes of a search are numbered in the order in which it meets them. */
typedef struct khaoz_tiles_pick_object_slot {
    khaoz_tiles_region_coord region;
    uint32_t slot;
    uint32_t archetype;
    int64_t object_id;
} khaoz_tiles_pick_object_slot;

/* The local box of one archetype. Without `found` its objects are not hit. */
typedef struct khaoz_tiles_pick_box {
    khaoz_tiles_vec3 low;
    khaoz_tiles_vec3 high;
    uint8_t found;
    uint8_t cut;
    uint8_t reserved[2];
} khaoz_tiles_pick_box;

/* The region holds the anchor tile, and the candidate is the place of the object in the given list. */
typedef struct khaoz_tiles_pick_object_hit {
    int64_t object_id;
    khaoz_tiles_region_coord region;
    uint32_t candidate;
    float distance;
    uint8_t starts_inside;
    uint8_t reserved[7];
} khaoz_tiles_pick_object_hit;

typedef struct khaoz_tiles_pick_result {
    khaoz_tiles_ray_hit surface;
    uint32_t object_count;
} khaoz_tiles_pick_result;

/* Searches the held version in region and slot order. A short buffer receives the first ones and the required count. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_pick_object_candidates(const void* view,
                                                                     const khaoz_tiles_ray_request* request,
                                                                     khaoz_tiles_pick_object_slot* candidates,
                                                                     uint32_t capacity, uint32_t* count,
                                                                     khaoz_tiles_product_outcome* outcome);

/* Reads the requested surface and object hits. The candidates are those of the same view and ray, and the boxes */
/* stand at the numbers of their archetypes. */
/* The regions, the water and the archetypes of the scene count for the surface. The cut counts for both. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_pick(const void* view, const khaoz_tiles_ray_request* request,
                                                   uint32_t kind, const khaoz_tiles_pick_inputs* scene,
                                                   const khaoz_tiles_pick_object_slot* candidates,
                                                   uint32_t candidate_count, const khaoz_tiles_pick_box* boxes,
                                                   uint32_t box_count, khaoz_tiles_pick_object_hit* hits,
                                                   uint32_t hit_capacity, khaoz_tiles_pick_result* result,
                                                   khaoz_tiles_product_outcome* outcome);

/* Samples the higher of the terrain and the walk surface under a body. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_query_body_height(const void* view, int32_t plane,
                                                                khaoz_tiles_height_point point, uint8_t with_walk,
                                                                float* height, khaoz_tiles_product_outcome* outcome);

typedef struct khaoz_tiles_collider_options {
    float wall_thickness;
    float blocked_height;
    float deck_thickness;
} khaoz_tiles_collider_options;

typedef struct khaoz_tiles_collider_row {
    int64_t object_id;
    khaoz_tiles_region_coord region;
    khaoz_tiles_tile_coord tile;
    khaoz_tiles_vec3 position;
    khaoz_tiles_vec3 half_extents;
    float orientation[4];
    khaoz_tiles_vec3 minimum;
    khaoz_tiles_vec3 maximum;
    uint32_t mesh_first;
    uint32_t mesh_count;
    uint8_t kind;
    uint8_t reserved[3];
} khaoz_tiles_collider_row;

typedef struct khaoz_tiles_collider_buffers {
    khaoz_tiles_collider_row* rows;
    khaoz_tiles_vec3* positions;
    int32_t* indices;
    uint32_t row_capacity;
    uint32_t point_capacity;
} khaoz_tiles_collider_buffers;

typedef struct khaoz_tiles_collider_counts {
    uint32_t rows_written;
    uint32_t rows_required;
    uint32_t points_written;
    uint32_t points_required;
    uint8_t hash[32];
} khaoz_tiles_collider_counts;

typedef struct khaoz_tiles_ground_snapshot_cell {
    int32_t x;
    int32_t z;
    uint32_t first;
    uint32_t count;
} khaoz_tiles_ground_snapshot_cell;

typedef struct khaoz_tiles_ground_snapshot_triangle {
    uint8_t a;
    uint8_t b;
    uint8_t c;
    uint8_t reserved;
    khaoz_tiles_vec3 first;
    khaoz_tiles_vec3 second;
    khaoz_tiles_vec3 third;
} khaoz_tiles_ground_snapshot_triangle;

typedef struct khaoz_tiles_ground_snapshot_buffers {
    khaoz_tiles_ground_snapshot_cell* cells;
    khaoz_tiles_ground_snapshot_triangle* triangles;
    uint32_t cell_capacity;
    uint32_t triangle_capacity;
} khaoz_tiles_ground_snapshot_buffers;

typedef struct khaoz_tiles_ground_snapshot_counts {
    uint32_t cells_written;
    uint32_t cells_required;
    uint32_t triangles_written;
    uint32_t triangles_required;
    float minimum_y;
    float maximum_y;
    uint8_t fingerprint[32];
    uint8_t content_id[32];
} khaoz_tiles_ground_snapshot_counts;

/* Plane-zero colliders in kind, region Z and X, then anchor Z, X and id order. */
/* Kinds are ground (0), wall (1), blocked (2), object (3), and walk surface (4). */
/* Each ground row addresses equal-length position and index slices. Indices are local to the slice. */
/* A short buffer reports all required counts and leaves the caller's arrays as they are. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_read_colliders(
    khaoz_worldstore_token lease, const khaoz_tiles_read_context* context, const khaoz_tiles_collider_options* options,
    const khaoz_tiles_collider_buffers* buffers, khaoz_tiles_collider_counts* counts,
    khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);

/* Drawable plane-zero tiles, their tile-local triangles, widened ground heights and the drawn-ground-v1 digest. */
/* Pass content_id as one to also compute the tile-content-v1 digest. */
/* A short buffer reports all required counts and leaves the caller's arrays as they are. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_tiles_read_ground_snapshot(
    khaoz_worldstore_token lease, const khaoz_tiles_read_context* context, uint8_t content_id,
    const khaoz_tiles_ground_snapshot_buffers* buffers, khaoz_tiles_ground_snapshot_counts* counts,
    khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);

#ifdef __cplusplus
}
#endif

#endif
