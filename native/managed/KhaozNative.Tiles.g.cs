using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace KhaozEngine.Native.Interop;

internal unsafe partial struct khaoz_tiles_byte_view
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;

    [NativeTypeName("const uint8_t *")]
    public byte* bytes;

    [NativeTypeName("uint32_t")]
    public uint count;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal partial struct khaoz_tiles_digest256
{
    [NativeTypeName("uint8_t[32]")]
    public _bytes_e__FixedBuffer bytes;

    [InlineArray(32)]
    public partial struct _bytes_e__FixedBuffer
    {
        public byte e0;
    }
}

internal enum khaoz_tiles_refusal_family
{
    KHAOZ_TILES_FAMILY_WORLD = 1,
    KHAOZ_TILES_FAMILY_FOLIAGE = 2,
    KHAOZ_TILES_FAMILY_CLEARANCE = 3,
    KHAOZ_TILES_FAMILY_ADMISSION = 4,
    KHAOZ_TILES_FAMILY_INPUT_CONTRACT = 5,
    KHAOZ_TILES_FAMILY_WRITE = 6,
}

internal enum khaoz_tiles_scalar_presence
{
    KHAOZ_TILES_HAS_REGION = 1,
    KHAOZ_TILES_HAS_PLANE = 2,
    KHAOZ_TILES_HAS_OBJECT_ID = 4,
}

internal partial struct khaoz_tiles_refusal
{
    [NativeTypeName("uint8_t")]
    public byte present;

    [NativeTypeName("uint8_t")]
    public byte family;

    [NativeTypeName("uint8_t")]
    public byte has_reason;

    [NativeTypeName("uint8_t")]
    public byte reserved;

    [NativeTypeName("uint32_t")]
    public uint reason;

    [NativeTypeName("uint64_t")]
    public ulong scalar_presence;

    [NativeTypeName("int32_t")]
    public int rx;

    [NativeTypeName("int32_t")]
    public int rz;

    [NativeTypeName("int32_t")]
    public int plane;

    [NativeTypeName("uint32_t")]
    public uint reserved2;

    [NativeTypeName("int64_t")]
    public long object_id;

    [NativeTypeName("khaoz_worldstore_token")]
    public ulong detail;
}

internal enum khaoz_tiles_refusal_reason
{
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
}

internal enum khaoz_tiles_wire_type
{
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
    KHAOZ_TILES_WIRE_TILE_COORD = 18,
}

internal enum khaoz_tiles_refusal_field
{
    KHAOZ_TILES_FIELD_SOURCE = 1,
    KHAOZ_TILES_FIELD_FIELD = 2,
    KHAOZ_TILES_FIELD_EXPECTED_HASH = 3,
    KHAOZ_TILES_FIELD_ACTUAL_HASH = 4,
    KHAOZ_TILES_FIELD_FIRST_SOURCE = 5,
    KHAOZ_TILES_FIELD_SCHEMA_FIELDS = 6,
    KHAOZ_TILES_FIELD_SCHEMA_FINDINGS = 7,
    KHAOZ_TILES_FIELD_INNER_CAUSE = 8,
    KHAOZ_TILES_FIELD_TILE_X = 9,
    KHAOZ_TILES_FIELD_TILE_Z = 10,
    KHAOZ_TILES_FIELD_WORLD_DIRECTORY = 11,
    KHAOZ_TILES_FIELD_ACTUAL_PLANE_COUNT = 12,
    KHAOZ_TILES_FIELD_EXPECTED_PLANE_COUNT = 13,
    KHAOZ_TILES_FIELD_ARCHETYPE_ID = 14,
    KHAOZ_TILES_FIELD_COLLISION_KIND = 15,
    KHAOZ_TILES_FIELD_ARCHETYPE_IDS = 16,
    KHAOZ_TILES_FIELD_TILE = 17,
    KHAOZ_TILES_FIELD_PLANE_COUNT = 18,
    KHAOZ_TILES_FIELD_MARKER_NAME = 19,
    KHAOZ_TILES_FIELD_ACTUAL_REGION = 20,
    KHAOZ_TILES_FIELD_TILE_SIZE = 21,
    KHAOZ_TILES_FIELD_FORMAT_VERSION = 22,
    KHAOZ_TILES_FIELD_SUPPORTED_FORMAT_VERSION = 23,
    KHAOZ_TILES_FIELD_MIGRATION_FROM = 24,
    KHAOZ_TILES_FIELD_MIGRATION_TO = 25,
    KHAOZ_TILES_FIELD_LAYER_NAME = 26,
    KHAOZ_TILES_FIELD_ACTUAL_BYTE_COUNT = 27,
    KHAOZ_TILES_FIELD_EXPECTED_BYTE_COUNT = 28,
    KHAOZ_TILES_FIELD_RESOURCE_NAME = 29,
    KHAOZ_TILES_FIELD_WORLD_ID = 30,
    KHAOZ_TILES_FIELD_ISSUE_COUNT = 31,
    KHAOZ_TILES_FIELD_ISSUES = 32,
    KHAOZ_TILES_FIELD_PREFAB_NAME = 33,
    KHAOZ_TILES_FIELD_WIDTH = 34,
    KHAOZ_TILES_FIELD_HEIGHT = 35,
    KHAOZ_TILES_FIELD_ACTUAL_COUNT = 36,
    KHAOZ_TILES_FIELD_EXPECTED_COUNT = 37,
    KHAOZ_TILES_FIELD_MATERIAL_ID = 38,
    KHAOZ_TILES_FIELD_MATERIAL_NAME = 39,
    KHAOZ_TILES_FIELD_MATERIAL_COUNT = 40,
    KHAOZ_TILES_FIELD_MAXIMUM_MATERIAL_COUNT = 41,
    KHAOZ_TILES_FIELD_REFERENCE_MATERIAL_ID = 42,
    KHAOZ_TILES_FIELD_REFERENCE_MATERIAL_NAME = 43,
    KHAOZ_TILES_FIELD_EXPECTED_WIDTH = 44,
    KHAOZ_TILES_FIELD_EXPECTED_HEIGHT = 45,
    KHAOZ_TILES_FIELD_TEXTURE_PATH = 46,
    KHAOZ_TILES_FIELD_COLOUR_TEXT = 47,
    KHAOZ_TILES_FIELD_CHARACTER_INDEX = 48,
    KHAOZ_TILES_FIELD_CHARACTER = 49,
    KHAOZ_TILES_FIELD_SURFACE_INDEX = 50,
    KHAOZ_TILES_FIELD_COLLISION_BOX_INDEX = 51,
    KHAOZ_TILES_FIELD_VALUE = 52,
    KHAOZ_TILES_FIELD_MIN_FIELD = 53,
    KHAOZ_TILES_FIELD_MAX_FIELD = 54,
    KHAOZ_TILES_FIELD_MINIMUM = 55,
    KHAOZ_TILES_FIELD_MAXIMUM = 56,
    KHAOZ_TILES_FIELD_COMPANION_MATERIAL_ID = 57,
    KHAOZ_TILES_FIELD_COMPANION_MATERIAL_NAME = 58,
    KHAOZ_TILES_FIELD_FROM_DEGREES = 59,
    KHAOZ_TILES_FIELD_TO_DEGREES = 60,
    KHAOZ_TILES_FIELD_FROM_IS_DEFAULT = 61,
    KHAOZ_TILES_FIELD_TO_IS_DEFAULT = 62,
    KHAOZ_TILES_FIELD_EXPECTED_MAGIC = 63,
    KHAOZ_TILES_FIELD_ACTUAL_MAGIC = 64,
    KHAOZ_TILES_FIELD_MAX_VALUE = 65,
    KHAOZ_TILES_FIELD_BYTE_OFFSET = 66,
    KHAOZ_TILES_FIELD_BITS_PER_SAMPLE = 67,
    KHAOZ_TILES_FIELD_REQUIRED_BYTE_COUNT = 68,
    KHAOZ_TILES_FIELD_AVAILABLE_BYTE_COUNT = 69,
    KHAOZ_TILES_FIELD_PARSED_VALUE = 70,
    KHAOZ_TILES_FIELD_MESH_ROOT = 71,
    KHAOZ_TILES_FIELD_RESOLVED_MESH_ROOT = 72,
    KHAOZ_TILES_FIELD_OVERLAPS = 73,
    KHAOZ_TILES_FIELD_CELL_SIZE = 74,
    KHAOZ_TILES_FIELD_WAIVER_TAG = 75,
    KHAOZ_TILES_FIELD_RULE_NAME = 76,
    KHAOZ_TILES_FIELD_RULE_COUNT = 77,
    KHAOZ_TILES_FIELD_RULE_INDEX = 78,
    KHAOZ_TILES_FIELD_TOLERANCE = 79,
    KHAOZ_TILES_FIELD_TAG_COUNT = 80,
    KHAOZ_TILES_FIELD_TAG_INDEX = 81,
    KHAOZ_TILES_FIELD_TAG = 82,
    KHAOZ_TILES_FIELD_REQUIRED_TOOLS = 83,
    KHAOZ_TILES_FIELD_LAYER_ID = 84,
    KHAOZ_TILES_FIELD_LAYER_INDEX = 85,
    KHAOZ_TILES_FIELD_ORIGIN_X = 86,
    KHAOZ_TILES_FIELD_ORIGIN_Z = 87,
    KHAOZ_TILES_FIELD_SAMPLE_COUNT = 88,
    KHAOZ_TILES_FIELD_MAXIMUM_SAMPLE_COUNT = 89,
    KHAOZ_TILES_FIELD_SPACING = 90,
    KHAOZ_TILES_FIELD_SCALE_MIN = 91,
    KHAOZ_TILES_FIELD_SCALE_MAX = 92,
    KHAOZ_TILES_FIELD_ROOT_OFFSET = 93,
    KHAOZ_TILES_FIELD_DOOR_CLEARANCE = 94,
    KHAOZ_TILES_FIELD_EDGE_FADE = 95,
    KHAOZ_TILES_FIELD_ARCHETYPE_COUNT = 96,
    KHAOZ_TILES_FIELD_ARCHETYPE_INDEX = 97,
    KHAOZ_TILES_FIELD_WEIGHT = 98,
    KHAOZ_TILES_FIELD_TOTAL_WEIGHT = 99,
    KHAOZ_TILES_FIELD_PARAM_NAME = 100,
    KHAOZ_TILES_FIELD_FOLIAGE_EXPECTED_COUNT = 101,
    KHAOZ_TILES_FIELD_LIMIT = 102,
    KHAOZ_TILES_FIELD_ACTUAL = 103,
    KHAOZ_TILES_FIELD_DISK_ADDED_REGIONS = 104,
    KHAOZ_TILES_FIELD_DISK_REMOVED_REGIONS = 105,
    KHAOZ_TILES_FIELD_DISK_CHANGED_REGIONS = 106,
    KHAOZ_TILES_FIELD_DISK_OTHER_MANIFEST = 107,
    KHAOZ_TILES_FIELD_DISK_REGION_COMPARABLE = 108,
    KHAOZ_TILES_FIELD_FILE_SYSTEM_ERROR = 109,
}

internal enum khaoz_tiles_action
{
    KHAOZ_TILES_REMOVE = 1,
    KHAOZ_TILES_UPSERT = 2,
}

internal enum khaoz_tiles_selection
{
    KHAOZ_TILES_NONE = 0,
    KHAOZ_TILES_BUILDING = 1,
    KHAOZ_TILES_COMPLETE = 2,
}

internal enum khaoz_tiles_membership
{
    KHAOZ_TILES_RESIDENT = 1,
    KHAOZ_TILES_UNLOADED = 2,
    KHAOZ_TILES_ABSENT = 3,
}

internal enum khaoz_tiles_operation
{
    KHAOZ_TILES_FIELDS = 1,
    KHAOZ_TILES_REGION = 2,
    KHAOZ_TILES_WORLD_IDENTITY = 3,
    KHAOZ_TILES_CATALOG = 4,
    KHAOZ_TILES_RESIDENTS = 5,
    KHAOZ_TILES_MANIFEST = 6,
    KHAOZ_TILES_MEMBERSHIP = 7,
    KHAOZ_TILES_CATALOG_IDENTITY = 8,
}

internal enum khaoz_tiles_admission_reason
{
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
    KHAOZ_TILES_HASH_CASE_MISMATCH = 13,
}

internal partial struct khaoz_tiles_read_context
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;

    [NativeTypeName("uint64_t")]
    public ulong expected_lineage;

    [NativeTypeName("uint64_t")]
    public ulong expected_binding;
}

internal enum khaoz_tiles_block_kind
{
    KHAOZ_TILES_BLOCK_BYTES = 1,
    KHAOZ_TILES_BLOCK_SHORTS = 2,
    KHAOZ_TILES_BLOCK_OBJECTS = 3,
    KHAOZ_TILES_BLOCK_MARKERS = 4,
}

internal partial struct khaoz_tiles_text_place
{
    [NativeTypeName("uint32_t")]
    public uint offset;

    [NativeTypeName("uint32_t")]
    public uint length;
}

internal partial struct khaoz_tiles_object_slot
{
    [NativeTypeName("int64_t")]
    public long id;

    [NativeTypeName("int32_t")]
    public int x;

    [NativeTypeName("int32_t")]
    public int z;

    [NativeTypeName("int32_t")]
    public int plane;

    [NativeTypeName("int32_t")]
    public int rotation;

    public khaoz_tiles_text_place archetype;

    public khaoz_tiles_text_place tags;
}

internal partial struct khaoz_tiles_marker_slot
{
    [NativeTypeName("int32_t")]
    public int x;

    [NativeTypeName("int32_t")]
    public int z;

    [NativeTypeName("int32_t")]
    public int plane;

    public khaoz_tiles_text_place name;

    public khaoz_tiles_text_place tags;
}

internal partial struct khaoz_tiles_layer_counts
{
    [NativeTypeName("uint64_t")]
    public ulong buffers;

    [NativeTypeName("uint64_t")]
    public ulong bytes;

    [NativeTypeName("uint64_t")]
    public ulong holders;
}

internal unsafe partial struct khaoz_tiles_text_view
{
    [NativeTypeName("const uint16_t *")]
    public ushort* units;

    [NativeTypeName("uint32_t")]
    public uint count;

    [NativeTypeName("uint8_t")]
    public byte present;

    [NativeTypeName("uint8_t[3]")]
    public _reserved_e__FixedBuffer reserved;

    [InlineArray(3)]
    public partial struct _reserved_e__FixedBuffer
    {
        public byte e0;
    }
}

internal enum khaoz_tiles_region_state
{
    KHAOZ_TILES_REGION_GONE = 0,
    KHAOZ_TILES_REGION_LOADED = 1,
    KHAOZ_TILES_REGION_KNOWN = 2,
}

internal partial struct khaoz_tiles_plane_blocks
{
    [NativeTypeName("khaoz_worldstore_token[6]")]
    public _layers_e__FixedBuffer layers;

    [InlineArray(6)]
    public partial struct _layers_e__FixedBuffer
    {
        public ulong e0;
    }
}

internal unsafe partial struct khaoz_tiles_region_blocks
{
    [NativeTypeName("int32_t")]
    public int rx;

    [NativeTypeName("int32_t")]
    public int rz;

    [NativeTypeName("uint8_t")]
    public byte state;

    [NativeTypeName("uint8_t")]
    public byte cause;

    [NativeTypeName("uint8_t")]
    public byte arrived;

    [NativeTypeName("uint8_t")]
    public byte reserved;

    [NativeTypeName("uint32_t")]
    public uint plane_count;

    [NativeTypeName("const khaoz_tiles_plane_blocks *")]
    public khaoz_tiles_plane_blocks* planes;

    [NativeTypeName("khaoz_worldstore_token")]
    public ulong objects;

    [NativeTypeName("khaoz_worldstore_token")]
    public ulong markers;

    public khaoz_tiles_text_view hash;
}

internal unsafe partial struct khaoz_tiles_world_header
{
    public khaoz_tiles_text_view id;

    public khaoz_tiles_text_view display_name;

    [NativeTypeName("const khaoz_tiles_text_view *")]
    public khaoz_tiles_text_view* catalog_paths;

    [NativeTypeName("int64_t")]
    public long next_object_id;

    [NativeTypeName("uint32_t")]
    public uint catalog_path_count;

    [NativeTypeName("int32_t")]
    public int plane_count;

    public float tile_size;

    public float plane_height;
}

internal unsafe partial struct khaoz_tiles_handover
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;

    [NativeTypeName("uint64_t")]
    public ulong lineage;

    [NativeTypeName("uint64_t")]
    public ulong @base;

    [NativeTypeName("const khaoz_tiles_world_header *")]
    public khaoz_tiles_world_header* header;

    [NativeTypeName("const khaoz_tiles_byte_view *")]
    public khaoz_tiles_byte_view* foliage;

    [NativeTypeName("const khaoz_tiles_byte_view *")]
    public khaoz_tiles_byte_view* clearance;

    [NativeTypeName("const khaoz_tiles_byte_view *")]
    public khaoz_tiles_byte_view* index;

    [NativeTypeName("const khaoz_tiles_byte_view *")]
    public khaoz_tiles_byte_view* catalogs;

    [NativeTypeName("const khaoz_tiles_region_blocks *")]
    public khaoz_tiles_region_blocks* regions;

    [NativeTypeName("uint32_t")]
    public uint region_count;

    [NativeTypeName("uint32_t")]
    public uint loaded_count;
}

internal partial struct khaoz_tiles_publication_info
{
    [NativeTypeName("uint64_t")]
    public ulong lineage;

    [NativeTypeName("uint64_t")]
    public ulong generation;

    [NativeTypeName("uint64_t")]
    public ulong binding;

    [NativeTypeName("uint32_t")]
    public uint selection;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal partial struct khaoz_tiles_requirement
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;

    public khaoz_tiles_read_context context;

    [NativeTypeName("int32_t")]
    public int rx;

    [NativeTypeName("int32_t")]
    public int rz;

    [NativeTypeName("int32_t")]
    public int plane;

    [NativeTypeName("uint8_t")]
    public byte operation;

    [NativeTypeName("uint8_t")]
    public byte layers;

    [NativeTypeName("uint8_t")]
    public byte objects;

    [NativeTypeName("uint8_t")]
    public byte markers;
}

internal partial struct khaoz_tiles_admission_result
{
    [NativeTypeName("uint64_t")]
    public ulong generation;

    [NativeTypeName("uint32_t")]
    public uint membership;

    [NativeTypeName("uint8_t")]
    public byte admitted;

    [NativeTypeName("uint8_t")]
    public byte canonical_valid;

    [NativeTypeName("uint16_t")]
    public ushort reserved;
}

internal enum khaoz_tiles_outcome_kind
{
    KHAOZ_TILES_OUTCOME_NONE = 0,
    KHAOZ_TILES_OUTCOME_ARGUMENT_OUT_OF_RANGE = 1,
    KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE = 2,
    KHAOZ_TILES_OUTCOME_NULL_REFERENCE = 3,
    KHAOZ_TILES_OUTCOME_INVALID_OPERATION = 4,
    KHAOZ_TILES_OUTCOME_ARGUMENT = 5,
}

internal enum khaoz_tiles_outcome_parameter
{
    KHAOZ_TILES_PARAMETER_NONE = 0,
    KHAOZ_TILES_PARAMETER_PLANE = 1,
    KHAOZ_TILES_PARAMETER_P = 2,
    KHAOZ_TILES_PARAMETER_AGENT_SIZE = 3,
    KHAOZ_TILES_PARAMETER_D = 4,
    KHAOZ_TILES_PARAMETER_N = 5,
    KHAOZ_TILES_PARAMETER_MAX_RADIUS = 6,
    KHAOZ_TILES_PARAMETER_START = 7,
    KHAOZ_TILES_PARAMETER_PLANE_COUNT = 8,
}

internal enum khaoz_tiles_outcome_field
{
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
    KHAOZ_TILES_OUTCOME_FIELD_COLLISION_BOXES = 10,
}

internal enum khaoz_tiles_outcome_presence
{
    KHAOZ_TILES_OUTCOME_HAS_KEY = 1,
    KHAOZ_TILES_OUTCOME_HAS_PLANE = 2,
    KHAOZ_TILES_OUTCOME_HAS_INDEX = 4,
}

internal partial struct khaoz_tiles_product_outcome
{
    [NativeTypeName("uint8_t")]
    public byte kind;

    [NativeTypeName("uint8_t")]
    public byte parameter;

    [NativeTypeName("uint8_t")]
    public byte field;

    [NativeTypeName("uint8_t")]
    public byte reserved;

    [NativeTypeName("uint32_t")]
    public uint presence;

    [NativeTypeName("int32_t")]
    public int rx;

    [NativeTypeName("int32_t")]
    public int rz;

    [NativeTypeName("int32_t")]
    public int plane;

    [NativeTypeName("uint32_t")]
    public uint index;
}

internal enum khaoz_tiles_file_tag
{
    KHAOZ_TILES_ORIGINAL = 0,
    KHAOZ_TILES_MIGRATED_ORIGINAL = 1,
}

internal enum khaoz_tiles_input_failure
{
    KHAOZ_TILES_DUPLICATE_ROOT = 1,
    KHAOZ_TILES_UNICODE_DECODE = 3,
    KHAOZ_TILES_ARGUMENT_NULL = 4,
    KHAOZ_TILES_NULL_REFERENCE = 5,
    KHAOZ_TILES_INVALID_OPERATION = 6,
    KHAOZ_TILES_ARGUMENT_OUT_OF_RANGE = 7,
}

internal partial struct khaoz_tiles_region_coord
{
    [NativeTypeName("int32_t")]
    public int rx;

    [NativeTypeName("int32_t")]
    public int rz;
}

internal partial struct khaoz_tiles_tile_coord
{
    [NativeTypeName("int32_t")]
    public int x;

    [NativeTypeName("int32_t")]
    public int z;

    [NativeTypeName("int32_t")]
    public int plane;
}

internal enum khaoz_tiles_corner_mode
{
    KHAOZ_TILES_CORNER_LEGACY = 0,
    KHAOZ_TILES_CORNER_STRICT = 1,
}

internal enum khaoz_tiles_corner_availability
{
    KHAOZ_TILES_CORNER_MISSING = 0,
    KHAOZ_TILES_CORNER_KNOWN_UNLOADED = 1,
    KHAOZ_TILES_CORNER_AVAILABLE = 2,
}

internal enum khaoz_tiles_direction
{
    KHAOZ_TILES_DIRECTION_WEST = 0,
    KHAOZ_TILES_DIRECTION_EAST = 1,
    KHAOZ_TILES_DIRECTION_SOUTH = 2,
    KHAOZ_TILES_DIRECTION_NORTH = 3,
    KHAOZ_TILES_DIRECTION_SOUTHWEST = 4,
    KHAOZ_TILES_DIRECTION_SOUTHEAST = 5,
    KHAOZ_TILES_DIRECTION_NORTHWEST = 6,
    KHAOZ_TILES_DIRECTION_NORTHEAST = 7,
}

internal partial struct khaoz_tiles_corner_sample
{
    [NativeTypeName("int16_t")]
    public short height_cm;

    [NativeTypeName("int16_t")]
    public short source_cm;

    public float height_metres;

    public khaoz_tiles_region_coord owner;

    [NativeTypeName("int32_t")]
    public int source_plane;

    [NativeTypeName("uint8_t")]
    public byte has_owner;

    [NativeTypeName("uint8_t")]
    public byte authored;

    [NativeTypeName("uint8_t[2]")]
    public _reserved_e__FixedBuffer reserved;

    [InlineArray(2)]
    public partial struct _reserved_e__FixedBuffer
    {
        public byte e0;
    }
}

internal partial struct khaoz_tiles_corner_result
{
    public khaoz_tiles_corner_sample legacy;

    public khaoz_tiles_corner_sample strict;

    [NativeTypeName("khaoz_tiles_region_coord[4]")]
    public _inspected_e__FixedBuffer inspected;

    public khaoz_tiles_region_coord blocking_owner;

    [NativeTypeName("uint8_t")]
    public byte inspected_count;

    [NativeTypeName("uint8_t")]
    public byte availability;

    [NativeTypeName("uint8_t[2]")]
    public _reserved_e__FixedBuffer reserved;

    [InlineArray(4)]
    public partial struct _inspected_e__FixedBuffer
    {
        public khaoz_tiles_region_coord e0;
    }

    [InlineArray(2)]
    public partial struct _reserved_e__FixedBuffer
    {
        public byte e0;
    }
}

internal partial struct khaoz_tiles_height_request
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;

    public float world_x;

    public float world_z;

    [NativeTypeName("int32_t")]
    public int plane;
}

internal partial struct khaoz_tiles_height_result
{
    public float height_metres;

    [NativeTypeName("uint8_t")]
    public byte found;

    [NativeTypeName("uint8_t[3]")]
    public _reserved_e__FixedBuffer reserved;

    [InlineArray(3)]
    public partial struct _reserved_e__FixedBuffer
    {
        public byte e0;
    }
}

internal partial struct khaoz_tiles_corner_range
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;

    [NativeTypeName("int32_t")]
    public int plane;

    [NativeTypeName("int32_t")]
    public int x0;

    [NativeTypeName("int32_t")]
    public int x1;

    [NativeTypeName("int32_t")]
    public int z0;

    [NativeTypeName("int32_t")]
    public int z1;
}

internal enum khaoz_tiles_lattice_point
{
    KHAOZ_TILES_LATTICE_SW = 0,
    KHAOZ_TILES_LATTICE_SE = 1,
    KHAOZ_TILES_LATTICE_NW = 2,
    KHAOZ_TILES_LATTICE_NE = 3,
    KHAOZ_TILES_LATTICE_MID_S = 4,
    KHAOZ_TILES_LATTICE_MID_E = 5,
    KHAOZ_TILES_LATTICE_MID_N = 6,
    KHAOZ_TILES_LATTICE_MID_W = 7,
}

internal partial struct khaoz_tiles_vec3
{
    public float x;

    public float y;

    public float z;
}

internal partial struct khaoz_tiles_cell_request
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;

    public khaoz_tiles_tile_coord tile;

    [NativeTypeName("uint8_t")]
    public byte include_no_draw;

    [NativeTypeName("uint8_t[3]")]
    public _reserved_e__FixedBuffer reserved;

    [InlineArray(3)]
    public partial struct _reserved_e__FixedBuffer
    {
        public byte e0;
    }
}

internal partial struct khaoz_tiles_cell_desc
{
    [NativeTypeName("uint16_t")]
    public ushort underlay;

    [NativeTypeName("uint16_t")]
    public ushort overlay;

    [NativeTypeName("uint8_t")]
    public byte settings;

    [NativeTypeName("uint8_t")]
    public byte authored_shape;

    [NativeTypeName("uint8_t")]
    public byte raw_rotation;

    [NativeTypeName("uint8_t")]
    public byte effective_cut;

    [NativeTypeName("uint8_t")]
    public byte split_sw_ne;

    [NativeTypeName("uint8_t")]
    public byte drawable;

    [NativeTypeName("uint8_t[2]")]
    public _reserved_e__FixedBuffer reserved;

    [NativeTypeName("uint32_t")]
    public uint triangle_count;

    [InlineArray(2)]
    public partial struct _reserved_e__FixedBuffer
    {
        public byte e0;
    }
}

internal partial struct khaoz_tiles_lattice_triangle
{
    [NativeTypeName("uint8_t")]
    public byte a;

    [NativeTypeName("uint8_t")]
    public byte b;

    [NativeTypeName("uint8_t")]
    public byte c;

    [NativeTypeName("uint8_t")]
    public byte overlay;
}

internal unsafe partial struct khaoz_tiles_triangle_buffers
{
    public khaoz_tiles_lattice_triangle* triangles;

    [NativeTypeName("uint32_t")]
    public uint triangle_capacity;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal partial struct khaoz_tiles_triangle_counts
{
    [NativeTypeName("uint32_t")]
    public uint triangles_written;

    [NativeTypeName("uint32_t")]
    public uint triangles_required;
}

internal unsafe partial struct khaoz_tiles_mesh_buffers
{
    public khaoz_tiles_vec3* positions;

    [NativeTypeName("int32_t *")]
    public int* indices;

    [NativeTypeName("uint32_t")]
    public uint position_capacity;

    [NativeTypeName("uint32_t")]
    public uint index_capacity;
}

internal partial struct khaoz_tiles_mesh_counts
{
    [NativeTypeName("uint32_t")]
    public uint positions_written;

    [NativeTypeName("uint32_t")]
    public uint positions_required;

    [NativeTypeName("uint32_t")]
    public uint indices_written;

    [NativeTypeName("uint32_t")]
    public uint indices_required;
}

internal partial struct khaoz_tiles_lattice_request
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;

    public khaoz_tiles_tile_coord tile;

    [NativeTypeName("int32_t")]
    public int origin_x;

    [NativeTypeName("int32_t")]
    public int origin_z;

    [NativeTypeName("uint8_t")]
    public byte point;

    [NativeTypeName("uint8_t[3]")]
    public _reserved_e__FixedBuffer reserved;

    [InlineArray(3)]
    public partial struct _reserved_e__FixedBuffer
    {
        public byte e0;
    }
}

internal partial struct khaoz_tiles_ray_request
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;

    [NativeTypeName("int32_t")]
    public int plane;

    public khaoz_tiles_vec3 origin;

    public khaoz_tiles_vec3 direction;

    public float max_metres;
}

internal partial struct khaoz_tiles_ray_hit
{
    public khaoz_tiles_tile_coord tile;

    public khaoz_tiles_vec3 point;

    public float distance_metres;

    [NativeTypeName("uint8_t")]
    public byte found;

    [NativeTypeName("uint8_t[3]")]
    public _reserved_e__FixedBuffer reserved;

    [InlineArray(3)]
    public partial struct _reserved_e__FixedBuffer
    {
        public byte e0;
    }
}

internal partial struct khaoz_tiles_yaw_desc
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;

    [NativeTypeName("int32_t")]
    public int rotation;

    public float yaw_offset_degrees;
}

internal enum khaoz_tiles_placement_mode
{
    KHAOZ_TILES_PLACEMENT_SUPPLIED = 0,
    KHAOZ_TILES_PLACEMENT_ATTACHED = 1,
}

internal partial struct khaoz_tiles_placement_desc
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;

    public khaoz_tiles_region_coord region;

    [NativeTypeName("uint32_t")]
    public uint object_slot;

    public khaoz_tiles_tile_coord anchor_tile;

    [NativeTypeName("int32_t")]
    public int size_x;

    [NativeTypeName("int32_t")]
    public int size_z;

    [NativeTypeName("int32_t")]
    public int rotation;

    public float yaw_offset_degrees;

    [NativeTypeName("int32_t")]
    public int origin_x;

    [NativeTypeName("int32_t")]
    public int origin_z;

    [NativeTypeName("uint8_t")]
    public byte mode;

    [NativeTypeName("uint8_t[3]")]
    public _reserved_e__FixedBuffer reserved;

    [InlineArray(3)]
    public partial struct _reserved_e__FixedBuffer
    {
        public byte e0;
    }
}

internal partial struct khaoz_tiles_placement_row
{
    [NativeTypeName("int64_t")]
    public long object_id;

    public khaoz_tiles_region_coord region;

    [NativeTypeName("uint32_t")]
    public uint object_slot;

    public khaoz_tiles_tile_coord anchor_tile;

    [NativeTypeName("int32_t")]
    public int rotation;

    [NativeTypeName("int32_t")]
    public int rotated_size_x;

    [NativeTypeName("int32_t")]
    public int rotated_size_z;

    public float yaw_radians;

    public float cos_yaw;

    public float sin_yaw;

    public khaoz_tiles_vec3 anchor;

    public float anchor_local_x;

    public float anchor_local_z;

    [NativeTypeName("float[16]")]
    public _local_to_world_e__FixedBuffer local_to_world;

    [NativeTypeName("float[4]")]
    public _orientation_e__FixedBuffer orientation;

    [NativeTypeName("uint8_t")]
    public byte has_object;

    [NativeTypeName("uint8_t")]
    public byte resolved;

    [NativeTypeName("uint8_t")]
    public byte roof;

    [NativeTypeName("uint8_t")]
    public byte reserved;

    [InlineArray(16)]
    public partial struct _local_to_world_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _orientation_e__FixedBuffer
    {
        public float e0;
    }
}

internal partial struct khaoz_tiles_text_range
{
    [NativeTypeName("uint32_t")]
    public uint offset_bytes;

    [NativeTypeName("uint32_t")]
    public uint length_bytes;

    [NativeTypeName("uint8_t")]
    public byte present;

    [NativeTypeName("uint8_t[3]")]
    public _reserved_e__FixedBuffer reserved;

    [InlineArray(3)]
    public partial struct _reserved_e__FixedBuffer
    {
        public byte e0;
    }
}

internal partial struct khaoz_tiles_walk_row
{
    [NativeTypeName("int64_t")]
    public long object_id;

    public khaoz_tiles_region_coord region;

    [NativeTypeName("int32_t")]
    public int plane;

    [NativeTypeName("uint32_t")]
    public uint object_slot;

    [NativeTypeName("uint32_t")]
    public uint surface_slot;

    public khaoz_tiles_text_range archetype_key;

    public khaoz_tiles_tile_coord anchor_tile;

    [NativeTypeName("int32_t")]
    public int rotated_size_x;

    [NativeTypeName("int32_t")]
    public int rotated_size_z;

    public float mesh_min_x;

    public float mesh_max_x;

    public float mesh_min_z;

    public float mesh_max_z;

    public float anchor_local_x;

    public float anchor_local_z;

    public float legacy_world_x;

    public float legacy_world_z;

    public float anchor_y;

    public float local_height;

    public float top_y;

    public float cos_yaw;

    public float sin_yaw;

    [NativeTypeName("uint8_t")]
    public byte roof;

    [NativeTypeName("uint8_t")]
    public byte valid;

    [NativeTypeName("uint8_t[6]")]
    public _reserved_e__FixedBuffer reserved;

    [InlineArray(6)]
    public partial struct _reserved_e__FixedBuffer
    {
        public byte e0;
    }
}

internal unsafe partial struct khaoz_tiles_walk_buffers
{
    public khaoz_tiles_walk_row* rows;

    [NativeTypeName("uint8_t *")]
    public byte* text;

    [NativeTypeName("uint32_t")]
    public uint row_capacity;

    [NativeTypeName("uint32_t")]
    public uint text_capacity;
}

internal partial struct khaoz_tiles_walk_counts
{
    [NativeTypeName("uint32_t")]
    public uint rows_written;

    [NativeTypeName("uint32_t")]
    public uint rows_required;

    [NativeTypeName("uint32_t")]
    public uint text_written;

    [NativeTypeName("uint32_t")]
    public uint text_required;
}

internal partial struct khaoz_tiles_box
{
    public float min_x;

    public float max_x;

    public float min_y;

    public float max_y;

    public float min_z;

    public float max_z;

    public float yaw_degrees;
}

internal partial struct khaoz_tiles_box_request
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;

    public khaoz_tiles_region_coord region;

    [NativeTypeName("uint32_t")]
    public uint object_slot;

    [NativeTypeName("uint32_t")]
    public uint box_slot;

    public khaoz_tiles_tile_coord anchor_tile;

    [NativeTypeName("int32_t")]
    public int size_x;

    [NativeTypeName("int32_t")]
    public int size_z;

    [NativeTypeName("int32_t")]
    public int rotation;

    public float yaw_offset_degrees;

    public khaoz_tiles_box box;

    [NativeTypeName("uint8_t")]
    public byte mode;

    [NativeTypeName("uint8_t[3]")]
    public _reserved_e__FixedBuffer reserved;

    [InlineArray(3)]
    public partial struct _reserved_e__FixedBuffer
    {
        public byte e0;
    }
}

internal partial struct khaoz_tiles_placed_box
{
    [NativeTypeName("int64_t")]
    public long object_id;

    public khaoz_tiles_region_coord region;

    [NativeTypeName("int32_t")]
    public int plane;

    [NativeTypeName("uint32_t")]
    public uint object_slot;

    [NativeTypeName("uint32_t")]
    public uint box_slot;

    public khaoz_tiles_vec3 centre;

    public khaoz_tiles_vec3 half_extents;

    public float bottom;

    public float top;

    public float yaw_degrees;

    [NativeTypeName("float[4]")]
    public _orientation_e__FixedBuffer orientation;

    [NativeTypeName("uint8_t")]
    public byte found;

    [NativeTypeName("uint8_t[7]")]
    public _reserved_e__FixedBuffer reserved;

    [InlineArray(4)]
    public partial struct _orientation_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(7)]
    public partial struct _reserved_e__FixedBuffer
    {
        public byte e0;
    }
}

internal unsafe partial struct khaoz_tiles_box_buffers
{
    public khaoz_tiles_placed_box* boxes;

    [NativeTypeName("uint32_t")]
    public uint box_capacity;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal partial struct khaoz_tiles_box_counts
{
    [NativeTypeName("uint32_t")]
    public uint boxes_written;

    [NativeTypeName("uint32_t")]
    public uint boxes_required;
}

internal enum khaoz_tiles_collider_kind
{
    KHAOZ_TILES_COLLIDER_GROUND = 0,
    KHAOZ_TILES_COLLIDER_WALL = 1,
    KHAOZ_TILES_COLLIDER_BLOCKED = 2,
    KHAOZ_TILES_COLLIDER_OBJECT = 3,
    KHAOZ_TILES_COLLIDER_WALK_SURFACE = 4,
}

internal partial struct khaoz_tiles_authored_row
{
    [NativeTypeName("int64_t")]
    public long object_id;

    public khaoz_tiles_region_coord region;

    [NativeTypeName("int32_t")]
    public int plane;

    [NativeTypeName("uint32_t")]
    public uint object_slot;

    [NativeTypeName("uint32_t")]
    public uint part_slot;

    public khaoz_tiles_vec3 centre;

    public khaoz_tiles_vec3 half_extents;

    [NativeTypeName("float[4]")]
    public _orientation_e__FixedBuffer orientation;

    [NativeTypeName("uint8_t")]
    public byte kind;

    [NativeTypeName("uint8_t[3]")]
    public _reserved_e__FixedBuffer reserved;

    [InlineArray(4)]
    public partial struct _orientation_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(3)]
    public partial struct _reserved_e__FixedBuffer
    {
        public byte e0;
    }
}

internal unsafe partial struct khaoz_tiles_authored_buffers
{
    public khaoz_tiles_authored_row* boxes;

    public khaoz_tiles_authored_row* decks;

    [NativeTypeName("uint32_t")]
    public uint box_capacity;

    [NativeTypeName("uint32_t")]
    public uint deck_capacity;
}

internal partial struct khaoz_tiles_authored_counts
{
    [NativeTypeName("uint32_t")]
    public uint boxes_written;

    [NativeTypeName("uint32_t")]
    public uint boxes_required;

    [NativeTypeName("uint32_t")]
    public uint decks_written;

    [NativeTypeName("uint32_t")]
    public uint decks_required;
}

internal enum khaoz_tiles_mask_mode
{
    KHAOZ_TILES_MASK_RECTANGLES = 0,
    KHAOZ_TILES_MASK_COMPONENTS = 1,
}

internal unsafe partial struct khaoz_tiles_mask_desc
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;

    [NativeTypeName("const uint8_t *")]
    public byte* cells;

    [NativeTypeName("uint32_t")]
    public uint cell_count;

    [NativeTypeName("int32_t")]
    public int width;

    [NativeTypeName("int32_t")]
    public int height;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal partial struct khaoz_tiles_water_rectangle
{
    [NativeTypeName("int32_t")]
    public int x;

    [NativeTypeName("int32_t")]
    public int z;

    [NativeTypeName("int32_t")]
    public int width;

    [NativeTypeName("int32_t")]
    public int height;
}

internal partial struct khaoz_tiles_water_body
{
    public float surface_y_metres;

    [NativeTypeName("uint32_t")]
    public uint rectangle_offset;

    [NativeTypeName("uint32_t")]
    public uint rectangle_count;

    [NativeTypeName("uint8_t")]
    public byte has_surface;

    [NativeTypeName("uint8_t[3]")]
    public _reserved_e__FixedBuffer reserved;

    [InlineArray(3)]
    public partial struct _reserved_e__FixedBuffer
    {
        public byte e0;
    }
}

internal unsafe partial struct khaoz_tiles_water_buffers
{
    public khaoz_tiles_water_body* bodies;

    public khaoz_tiles_water_rectangle* rectangles;

    [NativeTypeName("uint32_t")]
    public uint body_capacity;

    [NativeTypeName("uint32_t")]
    public uint rectangle_capacity;
}

internal partial struct khaoz_tiles_water_counts
{
    [NativeTypeName("uint32_t")]
    public uint bodies_written;

    [NativeTypeName("uint32_t")]
    public uint bodies_required;

    [NativeTypeName("uint32_t")]
    public uint rectangles_written;

    [NativeTypeName("uint32_t")]
    public uint rectangles_required;
}

internal enum khaoz_tiles_identity_kind
{
    KHAOZ_TILES_IDENTITY_WORLD = 1,
    KHAOZ_TILES_IDENTITY_CATALOGS = 2,
    KHAOZ_TILES_IDENTITY_COMBINED = 3,
}

internal unsafe partial struct khaoz_tiles_hash_case
{
    public khaoz_tiles_region_coord key;

    [NativeTypeName("const uint16_t *")]
    public ushort* raw;

    [NativeTypeName("const uint16_t *")]
    public ushort* lower;

    [NativeTypeName("uint32_t")]
    public uint count;

    [NativeTypeName("uint32_t")]
    public uint present;
}

internal unsafe partial struct khaoz_tiles_manifest_desc
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;

    [NativeTypeName("const uint8_t *")]
    public byte* path;

    [NativeTypeName("const uint8_t *")]
    public byte* bytes;

    [NativeTypeName("uint32_t")]
    public uint path_bytes;

    [NativeTypeName("uint32_t")]
    public uint count;

    [NativeTypeName("uint32_t")]
    public uint tag;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal unsafe partial struct khaoz_tiles_region_input
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;

    [NativeTypeName("const uint8_t *")]
    public byte* path;

    [NativeTypeName("const uint8_t *")]
    public byte* bytes;

    [NativeTypeName("uint32_t")]
    public uint path_bytes;

    [NativeTypeName("uint32_t")]
    public uint count;

    public khaoz_tiles_region_coord requested;
}

internal unsafe partial struct khaoz_tiles_manifest_buffers
{
    [NativeTypeName("uint8_t *")]
    public byte* rows;

    [NativeTypeName("uint8_t *")]
    public byte* loaded;

    [NativeTypeName("uint32_t")]
    public uint row_capacity;

    [NativeTypeName("uint32_t")]
    public uint loaded_capacity;
}

internal partial struct khaoz_tiles_manifest_counts
{
    [NativeTypeName("uint64_t")]
    public ulong lineage;

    [NativeTypeName("uint32_t")]
    public uint rows_written;

    [NativeTypeName("uint32_t")]
    public uint rows_required;

    [NativeTypeName("uint32_t")]
    public uint loaded_written;

    [NativeTypeName("uint32_t")]
    public uint loaded_required;
}

internal unsafe partial struct khaoz_tiles_region_buffers
{
    [NativeTypeName("uint8_t *")]
    public byte* rows;

    [NativeTypeName("uint8_t *")]
    public byte* hash;

    [NativeTypeName("uint32_t")]
    public uint row_capacity;

    [NativeTypeName("uint32_t")]
    public uint hash_capacity;
}

internal partial struct khaoz_tiles_region_counts
{
    [NativeTypeName("uint64_t")]
    public ulong lineage;

    [NativeTypeName("uint64_t")]
    public ulong revision;

    public khaoz_tiles_region_coord key;

    [NativeTypeName("uint32_t")]
    public uint rows_written;

    [NativeTypeName("uint32_t")]
    public uint rows_required;

    [NativeTypeName("uint32_t")]
    public uint hash_written;

    [NativeTypeName("uint32_t")]
    public uint hash_required;

    [NativeTypeName("uint32_t")]
    public uint canonical_valid;

    [NativeTypeName("uint32_t")]
    public uint verified_original;
}

internal enum khaoz_tiles_write_reason
{
    KHAOZ_TILES_WRITE_NUMBER_NOT_FINITE = 1,
    KHAOZ_TILES_WRITE_MARKER_NAME_MISSING = 2,
    KHAOZ_TILES_WRITE_REGION_HASH_MISSING = 3,
    KHAOZ_TILES_WRITE_SLOT_EMPTY = 4,
    KHAOZ_TILES_WRITE_REGION_PAST_LAST_TILE = 5,
    KHAOZ_TILES_WRITE_PREFAB_PLANES_MISSING = 6,
}

internal unsafe partial struct khaoz_tiles_catalog_source
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;

    [NativeTypeName("const uint8_t *")]
    public byte* name;

    [NativeTypeName("const uint8_t *")]
    public byte* bytes;

    [NativeTypeName("uint32_t")]
    public uint name_bytes;

    [NativeTypeName("uint32_t")]
    public uint count;

    [NativeTypeName("uint32_t")]
    public uint is_file;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal unsafe partial struct khaoz_tiles_catalog_buffers
{
    [NativeTypeName("uint8_t *")]
    public byte* materials;

    [NativeTypeName("uint8_t *")]
    public byte* archetypes;

    [NativeTypeName("uint32_t")]
    public uint material_capacity;

    [NativeTypeName("uint32_t")]
    public uint archetype_capacity;
}

internal partial struct khaoz_tiles_catalog_counts
{
    [NativeTypeName("uint64_t")]
    public ulong lineage;

    [NativeTypeName("uint64_t")]
    public ulong binding;

    [NativeTypeName("uint32_t")]
    public uint materials_written;

    [NativeTypeName("uint32_t")]
    public uint materials_required;

    [NativeTypeName("uint32_t")]
    public uint archetypes_written;

    [NativeTypeName("uint32_t")]
    public uint archetypes_required;
}

internal unsafe partial struct khaoz_tiles_map_region
{
    public khaoz_tiles_region_coord key;

    [NativeTypeName("const uint16_t *")]
    public ushort* flags;

    [NativeTypeName("uint32_t")]
    public uint flag_count;

    [NativeTypeName("uint8_t")]
    public byte action;

    [NativeTypeName("uint8_t[3]")]
    public _reserved_e__FixedBuffer reserved;

    [InlineArray(3)]
    public partial struct _reserved_e__FixedBuffer
    {
        public byte e0;
    }
}

internal unsafe partial struct khaoz_tiles_map_patch
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;

    [NativeTypeName("uint64_t")]
    public ulong lineage;

    [NativeTypeName("uint64_t")]
    public ulong expected_base;

    [NativeTypeName("const khaoz_tiles_map_region *")]
    public khaoz_tiles_map_region* regions;

    [NativeTypeName("const khaoz_tiles_region_coord *")]
    public khaoz_tiles_region_coord* order;

    [NativeTypeName("uint32_t")]
    public uint region_count;

    [NativeTypeName("uint32_t")]
    public uint order_count;

    [NativeTypeName("int32_t")]
    public int plane_count;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal unsafe partial struct khaoz_tiles_map_buffers
{
    public khaoz_tiles_region_coord* keys;

    [NativeTypeName("uint16_t *")]
    public ushort* flags;

    [NativeTypeName("uint32_t")]
    public uint key_capacity;

    [NativeTypeName("uint32_t")]
    public uint flag_capacity;
}

internal partial struct khaoz_tiles_map_counts
{
    [NativeTypeName("int32_t")]
    public int plane_count;

    [NativeTypeName("uint32_t")]
    public uint keys_written;

    [NativeTypeName("uint32_t")]
    public uint keys_required;

    [NativeTypeName("uint32_t")]
    public uint flags_written;

    [NativeTypeName("uint32_t")]
    public uint flags_required;
}

internal partial struct khaoz_tiles_tile_rect
{
    [NativeTypeName("int32_t")]
    public int x;

    [NativeTypeName("int32_t")]
    public int z;

    [NativeTypeName("int32_t")]
    public int width;

    [NativeTypeName("int32_t")]
    public int height;
}

internal enum khaoz_tiles_collision_mode
{
    KHAOZ_TILES_COLLISION_FULL = 0,
    KHAOZ_TILES_COLLISION_INCREMENTAL = 1,
}

internal partial struct khaoz_tiles_collision_request
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;

    [NativeTypeName("khaoz_worldstore_token")]
    public ulong prior_map;

    public khaoz_tiles_read_context prior_context;

    public khaoz_tiles_tile_rect dirty;

    [NativeTypeName("int32_t")]
    public int plane;

    [NativeTypeName("uint8_t")]
    public byte mode;

    [NativeTypeName("uint8_t[3]")]
    public _reserved_e__FixedBuffer reserved;

    [InlineArray(3)]
    public partial struct _reserved_e__FixedBuffer
    {
        public byte e0;
    }
}

internal partial struct khaoz_tiles_collision_region
{
    public khaoz_tiles_region_coord key;

    [NativeTypeName("uint32_t")]
    public uint flag_offset;

    [NativeTypeName("uint32_t")]
    public uint flag_count;
}

internal partial struct khaoz_tiles_collision_operation
{
    public khaoz_tiles_region_coord key;

    [NativeTypeName("uint8_t")]
    public byte action;

    [NativeTypeName("uint8_t[3]")]
    public _reserved_e__FixedBuffer reserved;

    [InlineArray(3)]
    public partial struct _reserved_e__FixedBuffer
    {
        public byte e0;
    }
}

internal unsafe partial struct khaoz_tiles_collision_buffers
{
    public khaoz_tiles_collision_region* regions;

    [NativeTypeName("uint16_t *")]
    public ushort* flags;

    public khaoz_tiles_collision_operation* operations;

    [NativeTypeName("uint32_t")]
    public uint region_capacity;

    [NativeTypeName("uint32_t")]
    public uint flag_capacity;

    [NativeTypeName("uint32_t")]
    public uint operation_capacity;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal partial struct khaoz_tiles_collision_counts
{
    [NativeTypeName("int32_t")]
    public int plane_count;

    [NativeTypeName("uint32_t")]
    public uint regions_written;

    [NativeTypeName("uint32_t")]
    public uint regions_required;

    [NativeTypeName("uint32_t")]
    public uint flags_written;

    [NativeTypeName("uint32_t")]
    public uint flags_required;

    [NativeTypeName("uint32_t")]
    public uint operations_written;

    [NativeTypeName("uint32_t")]
    public uint operations_required;
}

internal enum khaoz_tiles_path_mode
{
    KHAOZ_TILES_PATH_SINGLE = 0,
    KHAOZ_TILES_PATH_ORDERED = 1,
}

internal unsafe partial struct khaoz_tiles_path_request
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;

    [NativeTypeName("const khaoz_tiles_tile_coord *")]
    public khaoz_tiles_tile_coord* goals;

    [NativeTypeName("uint32_t")]
    public uint goal_count;

    [NativeTypeName("int32_t")]
    public int plane;

    public khaoz_tiles_tile_coord start;

    public khaoz_tiles_tile_coord goal;

    [NativeTypeName("int32_t")]
    public int agent_size;

    [NativeTypeName("int32_t")]
    public int radius;

    [NativeTypeName("uint8_t")]
    public byte mode;

    [NativeTypeName("uint8_t[7]")]
    public _reserved_e__FixedBuffer reserved;

    [InlineArray(7)]
    public partial struct _reserved_e__FixedBuffer
    {
        public byte e0;
    }
}

internal partial struct khaoz_tiles_plane_tile
{
    [NativeTypeName("int32_t")]
    public int x;

    [NativeTypeName("int32_t")]
    public int z;
}

internal partial struct khaoz_tiles_path_record
{
    [NativeTypeName("uint64_t")]
    public ulong search;

    [NativeTypeName("int32_t")]
    public int plane;

    public khaoz_tiles_plane_tile start;

    public khaoz_tiles_plane_tile origin;

    public khaoz_tiles_plane_tile endpoint;

    [NativeTypeName("int32_t")]
    public int side;

    [NativeTypeName("uint32_t")]
    public uint length;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal partial struct khaoz_tiles_path_requirements
{
    [NativeTypeName("uint32_t")]
    public uint distances;

    [NativeTypeName("uint32_t")]
    public uint parents;

    [NativeTypeName("uint32_t")]
    public uint queue;

    [NativeTypeName("uint32_t")]
    public uint goal_cells;
}

internal unsafe partial struct khaoz_tiles_path_workspace
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;

    [NativeTypeName("int32_t *")]
    public int* distances;

    [NativeTypeName("uint8_t *")]
    public byte* parents;

    [NativeTypeName("int32_t *")]
    public int* queue;

    [NativeTypeName("int32_t *")]
    public int* goal_cells;

    [NativeTypeName("uint32_t")]
    public uint distance_capacity;

    [NativeTypeName("uint32_t")]
    public uint parent_capacity;

    [NativeTypeName("uint32_t")]
    public uint queue_capacity;

    [NativeTypeName("uint32_t")]
    public uint goal_cell_capacity;

    public khaoz_tiles_path_record active;

    public khaoz_tiles_path_requirements used;
}

internal partial struct khaoz_tiles_path_result
{
    public khaoz_tiles_path_record path;

    [NativeTypeName("int64_t")]
    public long expanded_cells;

    [NativeTypeName("int32_t")]
    public int goal_index;

    [NativeTypeName("uint32_t")]
    public uint searches;

    [NativeTypeName("uint8_t")]
    public byte reached;

    [NativeTypeName("uint8_t[7]")]
    public _reserved_e__FixedBuffer reserved;

    [InlineArray(7)]
    public partial struct _reserved_e__FixedBuffer
    {
        public byte e0;
    }
}

internal unsafe partial struct khaoz_tiles_path_buffers
{
    public khaoz_tiles_tile_coord* steps;

    [NativeTypeName("uint32_t")]
    public uint step_capacity;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal partial struct khaoz_tiles_path_counts
{
    [NativeTypeName("uint32_t")]
    public uint steps_written;

    [NativeTypeName("uint32_t")]
    public uint steps_required;
}

internal enum khaoz_tiles_clearance_demand
{
    KHAOZ_TILES_CLEARANCE_SAMPLES = 1,
    KHAOZ_TILES_CLEARANCE_SOLID = 2,
}

internal partial struct khaoz_tiles_clearance_input
{
    [NativeTypeName("uint32_t")]
    public uint ordinal;

    [NativeTypeName("uint8_t")]
    public byte demand;

    [NativeTypeName("uint8_t[3]")]
    public _reserved_e__FixedBuffer reserved;

    public khaoz_tiles_text_range mesh_ref;

    [InlineArray(3)]
    public partial struct _reserved_e__FixedBuffer
    {
        public byte e0;
    }
}

internal unsafe partial struct khaoz_tiles_clearance_input_buffers
{
    public khaoz_tiles_clearance_input* rows;

    [NativeTypeName("uint8_t *")]
    public byte* text;

    [NativeTypeName("uint32_t")]
    public uint row_capacity;

    [NativeTypeName("uint32_t")]
    public uint text_capacity;
}

internal partial struct khaoz_tiles_clearance_input_counts
{
    [NativeTypeName("uint32_t")]
    public uint rows_written;

    [NativeTypeName("uint32_t")]
    public uint rows_required;

    [NativeTypeName("uint32_t")]
    public uint text_written;

    [NativeTypeName("uint32_t")]
    public uint text_required;
}

internal enum khaoz_tiles_acquisition
{
    KHAOZ_TILES_ACQUISITION_LOADED = 0,
    KHAOZ_TILES_ACQUISITION_MISSING = 1,
    KHAOZ_TILES_ACQUISITION_NULL_SUCCESS = 2,
    KHAOZ_TILES_ACQUISITION_ARGUMENT_FAILURE = 3,
}

internal unsafe partial struct khaoz_tiles_clearance_mesh_desc
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;

    [NativeTypeName("const khaoz_tiles_vec3 *")]
    public khaoz_tiles_vec3* positions;

    [NativeTypeName("const int32_t *")]
    public int* indices;

    [NativeTypeName("uint32_t")]
    public uint position_count;

    [NativeTypeName("uint32_t")]
    public uint index_count;

    [NativeTypeName("uint32_t")]
    public uint ordinal;

    [NativeTypeName("uint8_t")]
    public byte outcome;

    [NativeTypeName("uint8_t[3]")]
    public _reserved_e__FixedBuffer reserved;

    [InlineArray(3)]
    public partial struct _reserved_e__FixedBuffer
    {
        public byte e0;
    }
}

internal partial struct khaoz_tiles_clearance_math
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;

    [NativeTypeName("uint8_t")]
    public byte fused_steps;

    [NativeTypeName("uint8_t")]
    public byte sse_inverse;

    [NativeTypeName("uint8_t[2]")]
    public _reserved_e__FixedBuffer reserved;

    [InlineArray(2)]
    public partial struct _reserved_e__FixedBuffer
    {
        public byte e0;
    }
}

internal enum khaoz_tiles_clearance_issue_code
{
    KHAOZ_TILES_CLEARANCE_RULE_ISSUE = 1,
    KHAOZ_TILES_CLEARANCE_MESH_ISSUE = 2,
    KHAOZ_TILES_CLEARANCE_OVERLAP_ISSUE = 3,
}

internal enum khaoz_tiles_clearance_side
{
    KHAOZ_TILES_CLEARANCE_SUBJECT = 0,
    KHAOZ_TILES_CLEARANCE_OBSTACLE = 1,
}

internal enum khaoz_tiles_clearance_mesh_failure
{
    KHAOZ_TILES_CLEARANCE_MESH_NONE = 0,
    KHAOZ_TILES_CLEARANCE_MESH_BLANK_REFERENCE = 1,
    KHAOZ_TILES_CLEARANCE_MESH_MISSING = 2,
    KHAOZ_TILES_CLEARANCE_MESH_NULL_SUCCESS = 3,
    KHAOZ_TILES_CLEARANCE_MESH_ARGUMENT_FAILURE = 4,
    KHAOZ_TILES_CLEARANCE_MESH_PARTIAL_TRIANGLE = 5,
    KHAOZ_TILES_CLEARANCE_MESH_NO_TRIANGLES = 6,
    KHAOZ_TILES_CLEARANCE_MESH_POSITION_NOT_FINITE = 7,
    KHAOZ_TILES_CLEARANCE_MESH_INDEX_OUT_OF_RANGE = 8,
    KHAOZ_TILES_CLEARANCE_MESH_TOO_MANY_CELLS = 9,
}

internal enum khaoz_tiles_clearance_issue_presence
{
    KHAOZ_TILES_CLEARANCE_HAS_PLACE = 1,
    KHAOZ_TILES_CLEARANCE_HAS_RESOURCE = 2,
    KHAOZ_TILES_CLEARANCE_HAS_ELEMENT = 4,
    KHAOZ_TILES_CLEARANCE_HAS_CELLS = 8,
}

internal partial struct khaoz_tiles_clearance_object
{
    [NativeTypeName("int64_t")]
    public long id;

    public khaoz_tiles_tile_coord tile;

    public khaoz_tiles_text_range archetype;
}

internal partial struct khaoz_tiles_clearance_issue
{
    [NativeTypeName("uint8_t")]
    public byte code;

    [NativeTypeName("uint8_t")]
    public byte side;

    [NativeTypeName("uint8_t")]
    public byte mesh_failure;

    [NativeTypeName("uint8_t")]
    public byte presence;

    [NativeTypeName("uint32_t")]
    public uint tag_offset;

    [NativeTypeName("uint32_t")]
    public uint tag_count;

    [NativeTypeName("uint32_t")]
    public uint resource;

    [NativeTypeName("uint32_t")]
    public uint element;

    public float depth;

    [NativeTypeName("int64_t")]
    public long requested_cells;

    public khaoz_tiles_text_range rule;

    public khaoz_tiles_text_range piece;

    public khaoz_tiles_text_range mesh_ref;

    public khaoz_tiles_region_coord region;

    [NativeTypeName("uint32_t")]
    public uint reserved;

    public khaoz_tiles_clearance_object subject;

    public khaoz_tiles_clearance_object obstacle;
}

internal enum khaoz_tiles_clearance_fatal
{
    KHAOZ_TILES_CLEARANCE_FATAL_NONE = 0,
    KHAOZ_TILES_CLEARANCE_FATAL_PLACEMENT = 1,
    KHAOZ_TILES_CLEARANCE_FATAL_SINGULAR_OBSTACLE = 2,
    KHAOZ_TILES_CLEARANCE_FATAL_TOO_MANY_SAMPLES = 3,
}

internal partial struct khaoz_tiles_clearance_failure
{
    [NativeTypeName("int64_t")]
    public long object_id;

    public khaoz_tiles_region_coord region;

    [NativeTypeName("uint32_t")]
    public uint slot;

    [NativeTypeName("int32_t")]
    public int plane;

    [NativeTypeName("uint32_t")]
    public uint resource;

    [NativeTypeName("uint8_t")]
    public byte kind;

    [NativeTypeName("uint8_t[3]")]
    public _reserved_e__FixedBuffer reserved;

    public khaoz_tiles_product_outcome outcome;

    [InlineArray(3)]
    public partial struct _reserved_e__FixedBuffer
    {
        public byte e0;
    }
}

internal unsafe partial struct khaoz_tiles_clearance_issue_buffers
{
    public khaoz_tiles_clearance_issue* rows;

    public khaoz_tiles_text_range* tags;

    [NativeTypeName("uint8_t *")]
    public byte* text;

    [NativeTypeName("uint32_t")]
    public uint row_capacity;

    [NativeTypeName("uint32_t")]
    public uint tag_capacity;

    [NativeTypeName("uint32_t")]
    public uint text_capacity;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal partial struct khaoz_tiles_clearance_issue_counts
{
    [NativeTypeName("uint32_t")]
    public uint rows_written;

    [NativeTypeName("uint32_t")]
    public uint rows_required;

    [NativeTypeName("uint32_t")]
    public uint tags_written;

    [NativeTypeName("uint32_t")]
    public uint tags_required;

    [NativeTypeName("uint32_t")]
    public uint text_written;

    [NativeTypeName("uint32_t")]
    public uint text_required;

    public khaoz_tiles_clearance_failure failure;
}

internal partial struct khaoz_tiles_map_region_block
{
    public khaoz_tiles_region_coord key;

    [NativeTypeName("khaoz_worldstore_token")]
    public ulong block;
}

internal enum khaoz_tiles_move_kind
{
    KHAOZ_TILES_MOVE_STAND = 0,
    KHAOZ_TILES_MOVE_STEP = 1,
}

internal partial struct khaoz_tiles_move_question
{
    public khaoz_tiles_tile_coord tile;

    [NativeTypeName("int32_t")]
    public int size;

    [NativeTypeName("uint8_t")]
    public byte kind;

    [NativeTypeName("uint8_t")]
    public byte direction;

    [NativeTypeName("uint8_t[2]")]
    public _reserved_e__FixedBuffer reserved;

    [InlineArray(2)]
    public partial struct _reserved_e__FixedBuffer
    {
        public byte e0;
    }
}

internal partial struct khaoz_tiles_path_question
{
    public khaoz_tiles_tile_coord start;

    [NativeTypeName("int32_t")]
    public int plane;

    [NativeTypeName("uint32_t")]
    public uint first_goal;

    [NativeTypeName("uint32_t")]
    public uint goal_count;

    [NativeTypeName("int32_t")]
    public int agent_size;

    [NativeTypeName("int32_t")]
    public int radius;

    [NativeTypeName("uint8_t")]
    public byte mode;

    [NativeTypeName("uint8_t[7]")]
    public _reserved_e__FixedBuffer reserved;

    [InlineArray(7)]
    public partial struct _reserved_e__FixedBuffer
    {
        public byte e0;
    }
}

internal partial struct khaoz_tiles_path_answer
{
    public khaoz_tiles_product_outcome outcome;

    [NativeTypeName("int64_t")]
    public long expanded_cells;

    [NativeTypeName("uint32_t")]
    public uint first_step;

    [NativeTypeName("uint32_t")]
    public uint step_count;

    [NativeTypeName("int32_t")]
    public int goal_index;

    [NativeTypeName("uint32_t")]
    public uint searches;

    [NativeTypeName("uint8_t")]
    public byte reached;

    [NativeTypeName("uint8_t[7]")]
    public _reserved_e__FixedBuffer reserved;

    [InlineArray(7)]
    public partial struct _reserved_e__FixedBuffer
    {
        public byte e0;
    }
}

internal unsafe partial struct khaoz_tiles_path_scratch
{
    [NativeTypeName("int32_t *")]
    public int* distances;

    [NativeTypeName("uint8_t *")]
    public byte* parents;

    [NativeTypeName("int32_t *")]
    public int* queue;

    [NativeTypeName("int32_t *")]
    public int* goal_cells;

    [NativeTypeName("uint32_t")]
    public uint cell_capacity;

    [NativeTypeName("uint32_t")]
    public uint goal_capacity;

    [NativeTypeName("uint32_t")]
    public uint clean_cells;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal unsafe partial struct khaoz_tiles_path_batch
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;

    [NativeTypeName("const khaoz_tiles_path_question *")]
    public khaoz_tiles_path_question* questions;

    [NativeTypeName("const khaoz_tiles_tile_coord *")]
    public khaoz_tiles_tile_coord* goals;

    public khaoz_tiles_path_answer* answers;

    public khaoz_tiles_tile_coord* steps;

    public khaoz_tiles_path_scratch scratch;

    [NativeTypeName("uint32_t")]
    public uint question_count;

    [NativeTypeName("uint32_t")]
    public uint goal_count;

    [NativeTypeName("uint32_t")]
    public uint step_capacity;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal partial struct khaoz_tiles_path_needs
{
    [NativeTypeName("uint32_t")]
    public uint cells;

    [NativeTypeName("uint32_t")]
    public uint goals;

    [NativeTypeName("uint32_t")]
    public uint steps;
}

internal enum khaoz_tiles_reach_kind
{
    KHAOZ_TILES_REACH_ANCHORS = 0,
    KHAOZ_TILES_REACH_CONTAINS = 1,
    KHAOZ_TILES_REACH_NEAREST = 2,
}

internal partial struct khaoz_tiles_reach_question
{
    public khaoz_tiles_tile_coord from;

    [NativeTypeName("int32_t")]
    public int x;

    [NativeTypeName("int32_t")]
    public int z;

    [NativeTypeName("int32_t")]
    public int width;

    [NativeTypeName("int32_t")]
    public int height;

    [NativeTypeName("int32_t")]
    public int plane;

    [NativeTypeName("int32_t")]
    public int agent_size;

    [NativeTypeName("int32_t")]
    public int radius;

    [NativeTypeName("uint8_t")]
    public byte kind;

    [NativeTypeName("uint8_t")]
    public byte policy;

    [NativeTypeName("uint8_t[2]")]
    public _reserved_e__FixedBuffer reserved;

    [InlineArray(2)]
    public partial struct _reserved_e__FixedBuffer
    {
        public byte e0;
    }
}

internal unsafe partial struct khaoz_tiles_reach_call
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;

    public khaoz_tiles_reach_question question;

    [NativeTypeName("uint32_t")]
    public uint reserved;

    public khaoz_tiles_tile_coord* anchors;

    public khaoz_tiles_tile_coord* steps;

    public khaoz_tiles_path_scratch scratch;

    [NativeTypeName("uint32_t")]
    public uint anchor_capacity;

    [NativeTypeName("uint32_t")]
    public uint step_capacity;
}

internal partial struct khaoz_tiles_reach_answer
{
    public khaoz_tiles_product_outcome outcome;

    [NativeTypeName("int64_t")]
    public long expanded_cells;

    public khaoz_tiles_tile_coord anchor;

    [NativeTypeName("uint32_t")]
    public uint anchor_count;

    [NativeTypeName("uint32_t")]
    public uint step_count;

    [NativeTypeName("uint32_t")]
    public uint searches;

    [NativeTypeName("uint8_t")]
    public byte found;

    [NativeTypeName("uint8_t")]
    public byte far_edge;

    [NativeTypeName("uint8_t[6]")]
    public _reserved_e__FixedBuffer reserved;

    [InlineArray(6)]
    public partial struct _reserved_e__FixedBuffer
    {
        public byte e0;
    }
}

internal partial struct khaoz_tiles_file_path
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;

    public khaoz_tiles_text_view path;
}

internal enum khaoz_tiles_file_inner_cause
{
    KHAOZ_TILES_INNER_FILE_NOT_FOUND = 7,
    KHAOZ_TILES_INNER_DIRECTORY_NOT_FOUND = 8,
    KHAOZ_TILES_INNER_ACCESS_DENIED = 9,
    KHAOZ_TILES_INNER_IO = 10,
    KHAOZ_TILES_INNER_END_OF_STREAM = 11,
}

internal partial struct khaoz_tiles_folder_id
{
    [NativeTypeName("uint64_t")]
    public ulong volume;

    [NativeTypeName("uint64_t")]
    public ulong file_id_low;

    [NativeTypeName("uint64_t")]
    public ulong file_id_high;
}

internal partial struct khaoz_tiles_file_revision
{
    public khaoz_tiles_digest256 digest;

    [NativeTypeName("uint32_t")]
    public uint state;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal enum khaoz_tiles_file_revision_state
{
    KHAOZ_TILES_REVISION_ABSENT = 0,
    KHAOZ_TILES_REVISION_PRESENT = 1,
    KHAOZ_TILES_REVISION_UNREADABLE = 2,
}

internal partial struct khaoz_tiles_file_world_info
{
    public khaoz_tiles_folder_id folder;

    public khaoz_tiles_file_revision revision;

    [NativeTypeName("uint32_t")]
    public uint region_count;

    [NativeTypeName("int32_t")]
    public int plane_count;
}

internal enum khaoz_tiles_file_data_kind
{
    KHAOZ_TILES_FILE_MANIFEST_BYTES = 1,
    KHAOZ_TILES_FILE_MANIFEST_ROWS = 2,
    KHAOZ_TILES_FILE_REGION_BYTES = 3,
    KHAOZ_TILES_FILE_PREFAB_ROWS = 4,
    KHAOZ_TILES_FILE_CATALOG_ROWS = 5,
    KHAOZ_TILES_FILE_SAVE_RECEIPT = 6,
}

internal unsafe partial struct khaoz_tiles_shared_block
{
    [NativeTypeName("khaoz_worldstore_token")]
    public ulong block;

    [NativeTypeName("const void *")]
    public void* address;

    [NativeTypeName("uint32_t")]
    public uint kind;

    [NativeTypeName("uint32_t")]
    public uint slots;

    [NativeTypeName("uint32_t")]
    public uint text_units;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal partial struct khaoz_tiles_map_baked_region
{
    public khaoz_tiles_region_coord key;

    public khaoz_tiles_shared_block flags;
}

internal partial struct khaoz_tiles_map_bake_counts
{
    [NativeTypeName("int32_t")]
    public int plane_count;

    [NativeTypeName("uint32_t")]
    public uint regions;
}

internal partial struct khaoz_tiles_map_rebake_area
{
    public khaoz_tiles_tile_rect rect;

    [NativeTypeName("int32_t")]
    public int plane;
}

internal unsafe partial struct khaoz_tiles_map_bake_edit
{
    [NativeTypeName("khaoz_worldstore_token")]
    public ulong token;

    [NativeTypeName("const khaoz_tiles_map_baked_region *")]
    public khaoz_tiles_map_baked_region* regions;

    [NativeTypeName("const khaoz_tiles_region_coord *")]
    public khaoz_tiles_region_coord* changed;

    [NativeTypeName("uint32_t")]
    public uint region_count;

    [NativeTypeName("uint32_t")]
    public uint changed_count;
}

internal partial struct khaoz_tiles_shared_plane
{
    [NativeTypeName("khaoz_tiles_shared_block[6]")]
    public _layers_e__FixedBuffer layers;

    [InlineArray(6)]
    public partial struct _layers_e__FixedBuffer
    {
        public khaoz_tiles_shared_block e0;
    }
}

internal partial struct khaoz_tiles_shared_region
{
    [NativeTypeName("uint32_t")]
    public uint plane_count;

    [NativeTypeName("uint32_t")]
    public uint reserved;

    public khaoz_tiles_shared_block objects;

    public khaoz_tiles_shared_block markers;
}

internal enum khaoz_tiles_save_flags
{
    KHAOZ_TILES_SAVE_FORCE = 1,
    KHAOZ_TILES_SAVE_REPLACE = 2,
    KHAOZ_TILES_SAVE_CREATE = 4,
    KHAOZ_TILES_SAVE_HOME = 8,
    KHAOZ_TILES_SAVE_BASELINE_KNOWN = 16,
    KHAOZ_TILES_SAVE_UNCERTAIN_KNOWN = 32,
}

internal unsafe partial struct khaoz_tiles_save_version_input
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;

    [NativeTypeName("khaoz_worldstore_token")]
    public ulong lease;

    [NativeTypeName("uint64_t")]
    public ulong expected_lineage;

    public khaoz_tiles_file_revision baseline;

    public khaoz_tiles_file_revision uncertain;

    [NativeTypeName("khaoz_worldstore_token")]
    public ulong baseline_world;

    [NativeTypeName("khaoz_worldstore_token")]
    public ulong uncertain_world;

    [NativeTypeName("const khaoz_tiles_region_coord *")]
    public khaoz_tiles_region_coord* changed;

    [NativeTypeName("uint32_t")]
    public uint changed_count;

    [NativeTypeName("uint32_t")]
    public uint flags;
}

internal partial struct khaoz_tiles_save_prepared
{
    [NativeTypeName("khaoz_worldstore_token")]
    public ulong plan;

    [NativeTypeName("khaoz_worldstore_token")]
    public ulong next_world;

    [NativeTypeName("khaoz_worldstore_token")]
    public ulong previous_world;

    public khaoz_tiles_file_revision next_revision;

    public khaoz_tiles_file_revision previous_revision;
}

internal enum khaoz_tiles_save_outcome
{
    KHAOZ_TILES_SAVE_REFUSED = 0,
    KHAOZ_TILES_SAVE_SAVED = 1,
    KHAOZ_TILES_SAVE_SAVED_WITH_LEFTOVERS = 2,
    KHAOZ_TILES_SAVE_UNCERTAIN = 3,
}

internal partial struct khaoz_tiles_save_reply
{
    [NativeTypeName("uint32_t")]
    public uint outcome;

    [NativeTypeName("uint32_t")]
    public uint promoted;

    [NativeTypeName("uint32_t")]
    public uint removed;

    [NativeTypeName("uint32_t")]
    public uint leftover;

    public khaoz_tiles_refusal refusal;
}

internal enum khaoz_tiles_finish_mode
{
    KHAOZ_TILES_FINISH_REPAIR = 0,
    KHAOZ_TILES_FINISH_VERIFY = 1,
}

internal partial struct khaoz_tiles_map_grid
{
    [NativeTypeName("int32_t")]
    public int left;

    [NativeTypeName("int32_t")]
    public int bottom;

    [NativeTypeName("int32_t")]
    public int stride;

    [NativeTypeName("uint32_t")]
    public uint width;

    [NativeTypeName("uint32_t")]
    public uint height;
}

internal partial struct khaoz_tiles_map_cell
{
    [NativeTypeName("uint32_t")]
    public uint material;

    public float height;

    public float water;
}

internal partial struct khaoz_tiles_height_point
{
    public float world_x;

    public float world_z;
}

internal partial struct khaoz_tiles_pick_region
{
    public khaoz_tiles_region_coord key;

    [NativeTypeName("uint32_t")]
    public uint has_ground_mesh;
}

internal partial struct khaoz_tiles_pick_water
{
    public float center_x;

    public float center_z;

    public float surface_y;

    public float half_extent_x;

    public float half_extent_z;
}

internal unsafe partial struct khaoz_tiles_pick_cut
{
    [NativeTypeName("const uint8_t *")]
    public byte* texels;

    [NativeTypeName("uint32_t")]
    public uint texel_bytes;

    [NativeTypeName("uint32_t")]
    public uint cells;

    public double origin_x;

    public double origin_y;

    public double origin_z;

    public float window_x;

    public float window_z;

    public float inverse_cell_size;

    public float base_y;

    public float inverse_step_y;
}

internal partial struct khaoz_tiles_pick_text_range
{
    [NativeTypeName("uint32_t")]
    public uint first_unit;

    [NativeTypeName("uint32_t")]
    public uint unit_count;
}

internal unsafe partial struct khaoz_tiles_pick_inputs
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;

    [NativeTypeName("const khaoz_tiles_pick_region *")]
    public khaoz_tiles_pick_region* regions;

    [NativeTypeName("const khaoz_tiles_pick_water *")]
    public khaoz_tiles_pick_water* water;

    [NativeTypeName("const khaoz_tiles_pick_cut *")]
    public khaoz_tiles_pick_cut* cut;

    [NativeTypeName("const khaoz_tiles_pick_text_range *")]
    public khaoz_tiles_pick_text_range* cut_archetypes;

    [NativeTypeName("const uint16_t *")]
    public ushort* cut_units;

    [NativeTypeName("uint32_t")]
    public uint region_count;

    [NativeTypeName("uint32_t")]
    public uint water_count;

    [NativeTypeName("uint32_t")]
    public uint cut_archetype_count;

    [NativeTypeName("uint32_t")]
    public uint cut_unit_count;
}

internal partial struct khaoz_tiles_walk_candidate
{
    public khaoz_tiles_ray_hit hit;

    [NativeTypeName("int64_t")]
    public long object_id;

    public khaoz_tiles_region_coord region;

    [NativeTypeName("uint32_t")]
    public uint object_slot;

    [NativeTypeName("uint32_t")]
    public uint surface_slot;
}

internal enum khaoz_tiles_pick_kind
{
    KHAOZ_TILES_PICK_SURFACE = 1,
    KHAOZ_TILES_PICK_OBJECTS = 2,
}

internal partial struct khaoz_tiles_pick_object_slot
{
    public khaoz_tiles_region_coord region;

    [NativeTypeName("uint32_t")]
    public uint slot;

    [NativeTypeName("uint32_t")]
    public uint archetype;

    [NativeTypeName("int64_t")]
    public long object_id;
}

internal partial struct khaoz_tiles_pick_box
{
    public khaoz_tiles_vec3 low;

    public khaoz_tiles_vec3 high;

    [NativeTypeName("uint8_t")]
    public byte found;

    [NativeTypeName("uint8_t")]
    public byte cut;

    [NativeTypeName("uint8_t[2]")]
    public _reserved_e__FixedBuffer reserved;

    [InlineArray(2)]
    public partial struct _reserved_e__FixedBuffer
    {
        public byte e0;
    }
}

internal partial struct khaoz_tiles_pick_object_hit
{
    [NativeTypeName("int64_t")]
    public long object_id;

    public khaoz_tiles_region_coord region;

    [NativeTypeName("uint32_t")]
    public uint archetype;

    public float distance;

    [NativeTypeName("uint8_t")]
    public byte starts_inside;

    [NativeTypeName("uint8_t[7]")]
    public _reserved_e__FixedBuffer reserved;

    [InlineArray(7)]
    public partial struct _reserved_e__FixedBuffer
    {
        public byte e0;
    }
}

internal partial struct khaoz_tiles_pick_result
{
    public khaoz_tiles_ray_hit surface;

    [NativeTypeName("uint32_t")]
    public uint object_count;
}

internal partial struct khaoz_tiles_collider_options
{
    public float wall_thickness;

    public float blocked_height;

    public float deck_thickness;
}

internal partial struct khaoz_tiles_collider_row
{
    [NativeTypeName("int64_t")]
    public long object_id;

    public khaoz_tiles_region_coord region;

    public khaoz_tiles_tile_coord tile;

    public khaoz_tiles_vec3 position;

    public khaoz_tiles_vec3 half_extents;

    [NativeTypeName("float[4]")]
    public _orientation_e__FixedBuffer orientation;

    public khaoz_tiles_vec3 minimum;

    public khaoz_tiles_vec3 maximum;

    [NativeTypeName("uint32_t")]
    public uint mesh_first;

    [NativeTypeName("uint32_t")]
    public uint mesh_count;

    [NativeTypeName("uint8_t")]
    public byte kind;

    [NativeTypeName("uint8_t[3]")]
    public _reserved_e__FixedBuffer reserved;

    [InlineArray(4)]
    public partial struct _orientation_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(3)]
    public partial struct _reserved_e__FixedBuffer
    {
        public byte e0;
    }
}

internal unsafe partial struct khaoz_tiles_collider_buffers
{
    public khaoz_tiles_collider_row* rows;

    public khaoz_tiles_vec3* positions;

    [NativeTypeName("int32_t *")]
    public int* indices;

    [NativeTypeName("uint32_t")]
    public uint row_capacity;

    [NativeTypeName("uint32_t")]
    public uint point_capacity;
}

internal partial struct khaoz_tiles_collider_counts
{
    [NativeTypeName("uint32_t")]
    public uint rows_written;

    [NativeTypeName("uint32_t")]
    public uint rows_required;

    [NativeTypeName("uint32_t")]
    public uint points_written;

    [NativeTypeName("uint32_t")]
    public uint points_required;

    [NativeTypeName("uint8_t[32]")]
    public _hash_e__FixedBuffer hash;

    [InlineArray(32)]
    public partial struct _hash_e__FixedBuffer
    {
        public byte e0;
    }
}

internal partial struct khaoz_tiles_ground_snapshot_cell
{
    [NativeTypeName("int32_t")]
    public int x;

    [NativeTypeName("int32_t")]
    public int z;

    [NativeTypeName("uint32_t")]
    public uint first;

    [NativeTypeName("uint32_t")]
    public uint count;
}

internal partial struct khaoz_tiles_ground_snapshot_triangle
{
    [NativeTypeName("uint8_t")]
    public byte a;

    [NativeTypeName("uint8_t")]
    public byte b;

    [NativeTypeName("uint8_t")]
    public byte c;

    [NativeTypeName("uint8_t")]
    public byte reserved;

    public khaoz_tiles_vec3 first;

    public khaoz_tiles_vec3 second;

    public khaoz_tiles_vec3 third;
}

internal unsafe partial struct khaoz_tiles_ground_snapshot_buffers
{
    public khaoz_tiles_ground_snapshot_cell* cells;

    public khaoz_tiles_ground_snapshot_triangle* triangles;

    [NativeTypeName("uint32_t")]
    public uint cell_capacity;

    [NativeTypeName("uint32_t")]
    public uint triangle_capacity;
}

internal partial struct khaoz_tiles_ground_snapshot_counts
{
    [NativeTypeName("uint32_t")]
    public uint cells_written;

    [NativeTypeName("uint32_t")]
    public uint cells_required;

    [NativeTypeName("uint32_t")]
    public uint triangles_written;

    [NativeTypeName("uint32_t")]
    public uint triangles_required;

    public float minimum_y;

    public float maximum_y;

    [NativeTypeName("uint8_t[32]")]
    public _fingerprint_e__FixedBuffer fingerprint;

    [NativeTypeName("uint8_t[32]")]
    public _content_id_e__FixedBuffer content_id;

    [InlineArray(32)]
    public partial struct _fingerprint_e__FixedBuffer
    {
        public byte e0;
    }

    [InlineArray(32)]
    public partial struct _content_id_e__FixedBuffer
    {
        public byte e0;
    }
}

internal static unsafe partial class KhaozNative
{
    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_begin_catalog([NativeTypeName("khaoz_worldstore_token")] ulong document, [NativeTypeName("uint32_t")] uint source_count, khaoz_tiles_publication_info* info, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_load_catalog_source([NativeTypeName("khaoz_worldstore_token")] ulong document, [NativeTypeName("uint32_t")] uint ordinal, [NativeTypeName("const khaoz_tiles_catalog_source *")] khaoz_tiles_catalog_source* source, khaoz_tiles_publication_info* info, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_finish_catalog([NativeTypeName("khaoz_worldstore_token")] ulong document, khaoz_tiles_publication_info* info, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_copy_catalog([NativeTypeName("khaoz_worldstore_token")] ulong lease, [NativeTypeName("const khaoz_tiles_read_context *")] khaoz_tiles_read_context* context, khaoz_tiles_catalog_buffers* buffers, khaoz_tiles_catalog_counts* counts, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_read_manifest([NativeTypeName("khaoz_worldstore_token")] ulong document, [NativeTypeName("const khaoz_tiles_manifest_desc *")] khaoz_tiles_manifest_desc* desc, khaoz_tiles_publication_info* info, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_read_original_region([NativeTypeName("khaoz_worldstore_token")] ulong document, [NativeTypeName("const khaoz_tiles_region_input *")] khaoz_tiles_region_input* input, khaoz_tiles_publication_info* info, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_copy_manifest([NativeTypeName("khaoz_worldstore_token")] ulong lease, khaoz_tiles_manifest_buffers* buffers, khaoz_tiles_manifest_counts* counts, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_read_region([NativeTypeName("khaoz_worldstore_token")] ulong lease, khaoz_tiles_region_coord key, khaoz_tiles_region_buffers* buffers, khaoz_tiles_region_counts* counts, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_block_create([NativeTypeName("uint32_t")] uint kind, [NativeTypeName("uint32_t")] uint count, [NativeTypeName("const void *")] void* values, [NativeTypeName("const uint16_t *")] ushort* texts, [NativeTypeName("uint32_t")] uint text_units, [NativeTypeName("khaoz_worldstore_token *")] ulong* block, void** data);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_block_release([NativeTypeName("khaoz_worldstore_token")] ulong block);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_block_usage(khaoz_tiles_layer_counts* counts);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_prepare_version([NativeTypeName("khaoz_worldstore_token")] ulong document, [NativeTypeName("const khaoz_tiles_handover *")] khaoz_tiles_handover* handover, khaoz_tiles_publication_info* info, khaoz_worldstore_lease_info* lease, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_publish_version([NativeTypeName("khaoz_worldstore_token")] ulong document, [NativeTypeName("khaoz_worldstore_token")] ulong lease, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_abandon_versions([NativeTypeName("khaoz_worldstore_token")] ulong document, khaoz_tiles_publication_info* shown);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_check_admission([NativeTypeName("khaoz_worldstore_token")] ulong lease, [NativeTypeName("const khaoz_tiles_requirement *")] khaoz_tiles_requirement* requirement, khaoz_tiles_admission_result* result, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_map_create([NativeTypeName("int32_t")] int plane_count, [NativeTypeName("khaoz_worldstore_token *")] ulong* map, [NativeTypeName("const void **")] void** view);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_map_release([NativeTypeName("khaoz_worldstore_token")] ulong map);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_map_set_regions([NativeTypeName("khaoz_worldstore_token")] ulong map, [NativeTypeName("const khaoz_tiles_map_region_block *")] khaoz_tiles_map_region_block* regions, [NativeTypeName("uint32_t")] uint count);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_map_can_move([NativeTypeName("const void *")] void* view, [NativeTypeName("const khaoz_tiles_move_question *")] khaoz_tiles_move_question* questions, [NativeTypeName("uint32_t")] uint count, [NativeTypeName("uint8_t *")] byte* answers);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_find_paths([NativeTypeName("const void *")] void* view, khaoz_tiles_path_batch* batch, khaoz_tiles_path_needs* needs);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_find_reach([NativeTypeName("const void *")] void* view, khaoz_tiles_reach_call* call, khaoz_tiles_reach_answer* answer, khaoz_tiles_path_needs* needs);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_patch_collision_map([NativeTypeName("khaoz_worldstore_token")] ulong document, [NativeTypeName("const khaoz_tiles_map_patch *")] khaoz_tiles_map_patch* patch, khaoz_tiles_publication_info* info, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_read_map([NativeTypeName("khaoz_worldstore_token")] ulong lease, [NativeTypeName("const khaoz_tiles_read_context *")] khaoz_tiles_read_context* context, [NativeTypeName("const khaoz_tiles_map_buffers *")] khaoz_tiles_map_buffers* buffers, khaoz_tiles_map_counts* counts, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_can_stand([NativeTypeName("khaoz_worldstore_token")] ulong lease, [NativeTypeName("const khaoz_tiles_read_context *")] khaoz_tiles_read_context* context, khaoz_tiles_tile_coord tile, [NativeTypeName("int32_t")] int size, [NativeTypeName("uint8_t *")] byte* result, khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_can_step([NativeTypeName("khaoz_worldstore_token")] ulong lease, [NativeTypeName("const khaoz_tiles_read_context *")] khaoz_tiles_read_context* context, khaoz_tiles_tile_coord tile, [NativeTypeName("uint8_t")] byte direction, [NativeTypeName("int32_t")] int size, [NativeTypeName("uint8_t *")] byte* result, khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_find_path([NativeTypeName("khaoz_worldstore_token")] ulong lease, [NativeTypeName("const khaoz_tiles_read_context *")] khaoz_tiles_read_context* context, [NativeTypeName("const khaoz_tiles_path_request *")] khaoz_tiles_path_request* request, khaoz_tiles_path_workspace* workspace, khaoz_tiles_path_requirements* required, khaoz_tiles_path_result* result, khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_read_path([NativeTypeName("const khaoz_tiles_path_workspace *")] khaoz_tiles_path_workspace* workspace, [NativeTypeName("const khaoz_tiles_path_result *")] khaoz_tiles_path_result* result, [NativeTypeName("const khaoz_tiles_path_buffers *")] khaoz_tiles_path_buffers* buffers, khaoz_tiles_path_counts* counts, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_read_identity([NativeTypeName("khaoz_worldstore_token")] ulong lease, [NativeTypeName("const khaoz_tiles_read_context *")] khaoz_tiles_read_context* context, [NativeTypeName("uint32_t")] uint kind, [NativeTypeName("const khaoz_tiles_hash_case *")] khaoz_tiles_hash_case* unloaded, [NativeTypeName("uint32_t")] uint count, khaoz_tiles_digest256* digest, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_read_corner([NativeTypeName("khaoz_worldstore_token")] ulong lease, [NativeTypeName("const khaoz_tiles_read_context *")] khaoz_tiles_read_context* context, khaoz_tiles_tile_coord tile, [NativeTypeName("uint8_t")] byte mode, khaoz_tiles_corner_result* result, khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_sample_bilinear([NativeTypeName("khaoz_worldstore_token")] ulong lease, [NativeTypeName("const khaoz_tiles_read_context *")] khaoz_tiles_read_context* context, [NativeTypeName("const khaoz_tiles_height_request *")] khaoz_tiles_height_request* request, khaoz_tiles_height_result* result, khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_lowest_corner([NativeTypeName("khaoz_worldstore_token")] ulong lease, [NativeTypeName("const khaoz_tiles_read_context *")] khaoz_tiles_read_context* context, [NativeTypeName("const khaoz_tiles_corner_range *")] khaoz_tiles_corner_range* range, [NativeTypeName("int16_t *")] short* lowest, [NativeTypeName("int64_t *")] long* corners_read, khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_sample_ground([NativeTypeName("khaoz_worldstore_token")] ulong lease, [NativeTypeName("const khaoz_tiles_read_context *")] khaoz_tiles_read_context* context, [NativeTypeName("const khaoz_tiles_height_request *")] khaoz_tiles_height_request* request, khaoz_tiles_height_result* result, khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_is_drawable([NativeTypeName("khaoz_worldstore_token")] ulong lease, [NativeTypeName("const khaoz_tiles_read_context *")] khaoz_tiles_read_context* context, khaoz_tiles_tile_coord tile, [NativeTypeName("uint8_t *")] byte* drawable, khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_describe_cell([NativeTypeName("khaoz_worldstore_token")] ulong lease, [NativeTypeName("const khaoz_tiles_read_context *")] khaoz_tiles_read_context* context, [NativeTypeName("const khaoz_tiles_cell_request *")] khaoz_tiles_cell_request* request, khaoz_tiles_cell_desc* cell, [NativeTypeName("const khaoz_tiles_triangle_buffers *")] khaoz_tiles_triangle_buffers* buffers, khaoz_tiles_triangle_counts* counts, khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_lattice_position([NativeTypeName("khaoz_worldstore_token")] ulong lease, [NativeTypeName("const khaoz_tiles_read_context *")] khaoz_tiles_read_context* context, [NativeTypeName("const khaoz_tiles_lattice_request *")] khaoz_tiles_lattice_request* request, khaoz_tiles_vec3* position, khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_read_ground_mesh([NativeTypeName("khaoz_worldstore_token")] ulong lease, [NativeTypeName("const khaoz_tiles_read_context *")] khaoz_tiles_read_context* context, khaoz_tiles_region_coord region, [NativeTypeName("int32_t")] int plane, [NativeTypeName("const khaoz_tiles_mesh_buffers *")] khaoz_tiles_mesh_buffers* buffers, khaoz_tiles_mesh_counts* counts, khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_raycast_ground([NativeTypeName("khaoz_worldstore_token")] ulong lease, [NativeTypeName("const khaoz_tiles_read_context *")] khaoz_tiles_read_context* context, [NativeTypeName("const khaoz_tiles_ray_request *")] khaoz_tiles_ray_request* request, khaoz_tiles_ray_hit* hit, khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_yaw_radians([NativeTypeName("const khaoz_tiles_yaw_desc *")] khaoz_tiles_yaw_desc* desc, float* radians, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_place_object([NativeTypeName("khaoz_worldstore_token")] ulong lease, [NativeTypeName("const khaoz_tiles_read_context *")] khaoz_tiles_read_context* context, [NativeTypeName("const khaoz_tiles_placement_desc *")] khaoz_tiles_placement_desc* desc, khaoz_tiles_placement_row* row, khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_read_walk_rows([NativeTypeName("khaoz_worldstore_token")] ulong lease, [NativeTypeName("const khaoz_tiles_read_context *")] khaoz_tiles_read_context* context, khaoz_tiles_region_coord region, [NativeTypeName("int32_t")] int plane, [NativeTypeName("const khaoz_tiles_walk_buffers *")] khaoz_tiles_walk_buffers* buffers, khaoz_tiles_walk_counts* counts, khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_sample_walk_surface([NativeTypeName("khaoz_worldstore_token")] ulong lease, [NativeTypeName("const khaoz_tiles_read_context *")] khaoz_tiles_read_context* context, [NativeTypeName("const khaoz_tiles_height_request *")] khaoz_tiles_height_request* request, khaoz_tiles_height_result* result, khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_raycast_walk_surface([NativeTypeName("khaoz_worldstore_token")] ulong lease, [NativeTypeName("const khaoz_tiles_read_context *")] khaoz_tiles_read_context* context, [NativeTypeName("const khaoz_tiles_ray_request *")] khaoz_tiles_ray_request* request, khaoz_tiles_ray_hit* hit, khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_place_box([NativeTypeName("khaoz_worldstore_token")] ulong lease, [NativeTypeName("const khaoz_tiles_read_context *")] khaoz_tiles_read_context* context, [NativeTypeName("const khaoz_tiles_box_request *")] khaoz_tiles_box_request* request, khaoz_tiles_placed_box* box, khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_read_placed_boxes([NativeTypeName("khaoz_worldstore_token")] ulong lease, [NativeTypeName("const khaoz_tiles_read_context *")] khaoz_tiles_read_context* context, khaoz_tiles_region_coord region, [NativeTypeName("int32_t")] int plane, [NativeTypeName("const khaoz_tiles_box_buffers *")] khaoz_tiles_box_buffers* buffers, khaoz_tiles_box_counts* counts, khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_read_physics_rows([NativeTypeName("khaoz_worldstore_token")] ulong lease, [NativeTypeName("const khaoz_tiles_read_context *")] khaoz_tiles_read_context* context, khaoz_tiles_region_coord region, [NativeTypeName("int32_t")] int plane, float thickness, [NativeTypeName("const khaoz_tiles_authored_buffers *")] khaoz_tiles_authored_buffers* buffers, khaoz_tiles_authored_counts* counts, khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_water_mask_rectangles([NativeTypeName("const khaoz_tiles_mask_desc *")] khaoz_tiles_mask_desc* mask, [NativeTypeName("uint8_t")] byte mode, [NativeTypeName("const khaoz_tiles_water_buffers *")] khaoz_tiles_water_buffers* buffers, khaoz_tiles_water_counts* counts, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_is_water([NativeTypeName("khaoz_worldstore_token")] ulong lease, [NativeTypeName("const khaoz_tiles_read_context *")] khaoz_tiles_read_context* context, khaoz_tiles_tile_coord tile, [NativeTypeName("uint8_t *")] byte* water, khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_read_water([NativeTypeName("khaoz_worldstore_token")] ulong lease, [NativeTypeName("const khaoz_tiles_read_context *")] khaoz_tiles_read_context* context, khaoz_tiles_region_coord region, [NativeTypeName("int32_t")] int plane, [NativeTypeName("const khaoz_tiles_water_buffers *")] khaoz_tiles_water_buffers* buffers, khaoz_tiles_water_counts* counts, khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_bake_collision([NativeTypeName("khaoz_worldstore_token")] ulong lease, [NativeTypeName("const khaoz_tiles_read_context *")] khaoz_tiles_read_context* context, [NativeTypeName("const khaoz_tiles_collision_request *")] khaoz_tiles_collision_request* request, [NativeTypeName("khaoz_worldstore_token *")] ulong* result, khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_read_collision([NativeTypeName("khaoz_worldstore_token")] ulong result, [NativeTypeName("const khaoz_tiles_collision_buffers *")] khaoz_tiles_collision_buffers* buffers, khaoz_tiles_collision_counts* counts, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_release_collision([NativeTypeName("khaoz_worldstore_token")] ulong result);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_prepare_clearance([NativeTypeName("khaoz_worldstore_token")] ulong lease, [NativeTypeName("const khaoz_tiles_read_context *")] khaoz_tiles_read_context* context, [NativeTypeName("khaoz_worldstore_token *")] ulong* plan, khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_read_clearance_inputs([NativeTypeName("khaoz_worldstore_token")] ulong plan, [NativeTypeName("const khaoz_tiles_clearance_input_buffers *")] khaoz_tiles_clearance_input_buffers* buffers, khaoz_tiles_clearance_input_counts* counts, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_release_clearance_plan([NativeTypeName("khaoz_worldstore_token")] ulong plan);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_check_clearance([NativeTypeName("khaoz_worldstore_token")] ulong plan, [NativeTypeName("const khaoz_tiles_clearance_math *")] khaoz_tiles_clearance_math* math, [NativeTypeName("const khaoz_tiles_clearance_mesh_desc *")] khaoz_tiles_clearance_mesh_desc* meshes, [NativeTypeName("uint32_t")] uint mesh_count, [NativeTypeName("khaoz_worldstore_token *")] ulong* result, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_read_clearance_issues([NativeTypeName("khaoz_worldstore_token")] ulong result, [NativeTypeName("const khaoz_tiles_clearance_issue_buffers *")] khaoz_tiles_clearance_issue_buffers* buffers, khaoz_tiles_clearance_issue_counts* counts, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_release_clearance_result([NativeTypeName("khaoz_worldstore_token")] ulong result);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_hash_bytes([NativeTypeName("const khaoz_tiles_byte_view *")] khaoz_tiles_byte_view* input, khaoz_tiles_digest256* digest);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_read_refusal([NativeTypeName("khaoz_worldstore_token")] ulong detail, [NativeTypeName("uint8_t *")] byte* dst, [NativeTypeName("uint32_t")] uint capacity, [NativeTypeName("uint32_t *")] uint* required);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_release_refusal([NativeTypeName("khaoz_worldstore_token")] ulong detail);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_map_bake([NativeTypeName("khaoz_worldstore_token")] ulong lease, [NativeTypeName("const khaoz_tiles_read_context *")] khaoz_tiles_read_context* context, [NativeTypeName("const uint64_t *")] ulong* ground_rows, [NativeTypeName("uint32_t")] uint row_count, khaoz_tiles_map_baked_region* regions, [NativeTypeName("uint32_t")] uint region_capacity, khaoz_tiles_map_bake_counts* counts, khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_map_rebake([NativeTypeName("khaoz_worldstore_token")] ulong lease, [NativeTypeName("const khaoz_tiles_read_context *")] khaoz_tiles_read_context* context, [NativeTypeName("khaoz_worldstore_token")] ulong map, [NativeTypeName("const khaoz_tiles_map_rebake_area *")] khaoz_tiles_map_rebake_area* areas, [NativeTypeName("uint32_t")] uint count, khaoz_tiles_map_bake_edit* edit, khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_map_exchange_bake([NativeTypeName("khaoz_worldstore_token")] ulong edit);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_map_release_bake([NativeTypeName("khaoz_worldstore_token")] ulong edit);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_capture_world([NativeTypeName("const khaoz_tiles_file_path *")] khaoz_tiles_file_path* directory, [NativeTypeName("khaoz_worldstore_token *")] ulong* capture, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_open_world([NativeTypeName("khaoz_worldstore_token")] ulong capture, [NativeTypeName("const khaoz_tiles_byte_view *")] khaoz_tiles_byte_view* migrated_utf8, [NativeTypeName("khaoz_worldstore_token *")] ulong* world, khaoz_tiles_file_world_info* info, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_file_data([NativeTypeName("khaoz_worldstore_token")] ulong owner, [NativeTypeName("uint32_t")] uint kind, [NativeTypeName("uint8_t *")] byte* destination, [NativeTypeName("uint32_t")] uint capacity, [NativeTypeName("uint32_t *")] uint* required);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_release_file([NativeTypeName("khaoz_worldstore_token")] ulong token);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_lock_world([NativeTypeName("const khaoz_tiles_file_path *")] khaoz_tiles_file_path* directory, [NativeTypeName("uint32_t")] uint create_directory, [NativeTypeName("khaoz_worldstore_token *")] ulong* locked_world, khaoz_tiles_folder_id* folder, [NativeTypeName("uint32_t *")] uint* exclusive, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_plan_version_save([NativeTypeName("khaoz_worldstore_token")] ulong locked_world, [NativeTypeName("const khaoz_tiles_save_version_input *")] khaoz_tiles_save_version_input* input, khaoz_tiles_save_prepared* prepared, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_commit_save([NativeTypeName("khaoz_worldstore_token")] ulong plan, khaoz_tiles_save_reply* reply);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_finish_save([NativeTypeName("khaoz_worldstore_token")] ulong locked_world, [NativeTypeName("uint32_t")] uint mode, khaoz_tiles_save_reply* reply);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_save_prefab([NativeTypeName("const khaoz_tiles_file_path *")] khaoz_tiles_file_path* path, [NativeTypeName("const khaoz_tiles_byte_view *")] khaoz_tiles_byte_view* rows, khaoz_tiles_save_reply* reply);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_hash_region_blocks([NativeTypeName("const khaoz_tiles_region_blocks *")] khaoz_tiles_region_blocks* region, khaoz_tiles_digest256* digest, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_load_file_region([NativeTypeName("const khaoz_tiles_file_path *")] khaoz_tiles_file_path* directory, khaoz_tiles_region_coord key, [NativeTypeName("const khaoz_tiles_text_view *")] khaoz_tiles_text_view* expected_hash, [NativeTypeName("int32_t")] int live_plane_count, [NativeTypeName("khaoz_worldstore_token *")] ulong* region, [NativeTypeName("uint32_t *")] uint* used_staged, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_read_region_file([NativeTypeName("const khaoz_tiles_file_path *")] khaoz_tiles_file_path* directory, khaoz_tiles_region_coord key, [NativeTypeName("const khaoz_tiles_text_view *")] khaoz_tiles_text_view* expected_hash, [NativeTypeName("khaoz_worldstore_token *")] ulong* bytes, [NativeTypeName("uint32_t *")] uint* used_staged, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_share_region([NativeTypeName("khaoz_worldstore_token")] ulong region, khaoz_tiles_shared_plane* planes, [NativeTypeName("uint32_t")] uint plane_capacity, khaoz_tiles_shared_region* shared, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_open_prefab([NativeTypeName("const khaoz_tiles_file_path *")] khaoz_tiles_file_path* path, [NativeTypeName("khaoz_worldstore_token *")] ulong* prefab, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_open_catalog([NativeTypeName("const khaoz_tiles_file_path *")] khaoz_tiles_file_path* path, [NativeTypeName("khaoz_worldstore_token *")] ulong* catalog, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_resolve_content_path([NativeTypeName("const khaoz_tiles_file_path *")] khaoz_tiles_file_path* root, [NativeTypeName("const khaoz_tiles_file_path *")] khaoz_tiles_file_path* directory, [NativeTypeName("const khaoz_tiles_text_view *")] khaoz_tiles_text_view* reference, [NativeTypeName("uint16_t *")] ushort* path, [NativeTypeName("uint32_t")] uint capacity, [NativeTypeName("uint32_t *")] uint* required, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_open_map_surface([NativeTypeName("khaoz_worldstore_token")] ulong lease, [NativeTypeName("const khaoz_tiles_read_context *")] khaoz_tiles_read_context* context, [NativeTypeName("int32_t")] int plane, [NativeTypeName("khaoz_worldstore_token *")] ulong* surface, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_read_map_surface([NativeTypeName("khaoz_worldstore_token")] ulong surface, khaoz_tiles_map_grid grid, khaoz_tiles_map_cell* cells, [NativeTypeName("uint32_t")] uint count, khaoz_tiles_product_outcome* outcome);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_release_map_surface([NativeTypeName("khaoz_worldstore_token")] ulong surface);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_hash_manifest_regions([NativeTypeName("khaoz_worldstore_token")] ulong lease, [NativeTypeName("const khaoz_tiles_read_context *")] khaoz_tiles_read_context* context, float tile_size, [NativeTypeName("int32_t")] int plane_count, float plane_height, [NativeTypeName("const khaoz_tiles_hash_case *")] khaoz_tiles_hash_case* regions, [NativeTypeName("uint32_t")] uint count, khaoz_tiles_digest256* digest, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_hold_query_view([NativeTypeName("khaoz_worldstore_token")] ulong lease, [NativeTypeName("const khaoz_tiles_read_context *")] khaoz_tiles_read_context* context, void** view, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_release_query_view(void* view);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    [SuppressGCTransition]
    public static extern int khaoz_tiles_query_corner_cm([NativeTypeName("const void *")] void* view, khaoz_tiles_tile_coord tile, [NativeTypeName("int16_t *")] short* height, khaoz_tiles_product_outcome* outcome);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_query_corner([NativeTypeName("const void *")] void* view, khaoz_tiles_tile_coord tile, [NativeTypeName("uint8_t")] byte mode, khaoz_tiles_corner_result* result, khaoz_tiles_product_outcome* outcome);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    [SuppressGCTransition]
    public static extern int khaoz_tiles_query_lattice_height([NativeTypeName("const void *")] void* view, [NativeTypeName("int32_t")] int plane, khaoz_tiles_height_point point, float* height, khaoz_tiles_product_outcome* outcome);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_query_corners([NativeTypeName("const void *")] void* view, [NativeTypeName("int32_t")] int plane, [NativeTypeName("const khaoz_tiles_tile_rect *")] khaoz_tiles_tile_rect* rectangle, [NativeTypeName("int16_t *")] short* heights, [NativeTypeName("uint32_t")] uint capacity, khaoz_tiles_product_outcome* outcome);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_query_ground_ray([NativeTypeName("const void *")] void* view, [NativeTypeName("const khaoz_tiles_ray_request *")] khaoz_tiles_ray_request* request, khaoz_tiles_ray_hit* hit, khaoz_tiles_product_outcome* outcome);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_query_lowest_corner([NativeTypeName("const void *")] void* view, [NativeTypeName("const khaoz_tiles_corner_range *")] khaoz_tiles_corner_range* range, [NativeTypeName("int16_t *")] short* height, [NativeTypeName("int64_t *")] long* corners_read, khaoz_tiles_product_outcome* outcome);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_query_supplied_box([NativeTypeName("const void *")] void* view, [NativeTypeName("const khaoz_tiles_box_request *")] khaoz_tiles_box_request* request, [NativeTypeName("const khaoz_tiles_corner_range *")] khaoz_tiles_corner_range* loaded, khaoz_tiles_placed_box* box, khaoz_tiles_product_outcome* outcome);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_query_walk_height([NativeTypeName("const void *")] void* view, [NativeTypeName("int32_t")] int plane, khaoz_tiles_height_point point, khaoz_tiles_height_result* height, khaoz_tiles_product_outcome* outcome);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_query_walk_ray([NativeTypeName("const void *")] void* view, [NativeTypeName("const khaoz_tiles_ray_request *")] khaoz_tiles_ray_request* request, khaoz_tiles_ray_hit* hit, khaoz_tiles_product_outcome* outcome);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_query_walk_hits([NativeTypeName("const void *")] void* view, [NativeTypeName("const khaoz_tiles_ray_request *")] khaoz_tiles_ray_request* request, khaoz_tiles_walk_candidate* candidates, [NativeTypeName("uint32_t")] uint capacity, [NativeTypeName("uint32_t *")] uint* required, khaoz_tiles_product_outcome* outcome);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_pick_object_candidates([NativeTypeName("const void *")] void* view, [NativeTypeName("const khaoz_tiles_ray_request *")] khaoz_tiles_ray_request* request, khaoz_tiles_pick_object_slot* candidates, [NativeTypeName("uint32_t")] uint capacity, [NativeTypeName("uint32_t *")] uint* count, khaoz_tiles_product_outcome* outcome);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_pick([NativeTypeName("const void *")] void* view, [NativeTypeName("const khaoz_tiles_ray_request *")] khaoz_tiles_ray_request* request, [NativeTypeName("uint32_t")] uint kind, [NativeTypeName("const khaoz_tiles_pick_inputs *")] khaoz_tiles_pick_inputs* scene, [NativeTypeName("const khaoz_tiles_pick_object_slot *")] khaoz_tiles_pick_object_slot* candidates, [NativeTypeName("uint32_t")] uint candidate_count, [NativeTypeName("const khaoz_tiles_pick_box *")] khaoz_tiles_pick_box* boxes, [NativeTypeName("uint32_t")] uint box_count, khaoz_tiles_pick_object_hit* hits, [NativeTypeName("uint32_t")] uint hit_capacity, khaoz_tiles_pick_result* result, khaoz_tiles_product_outcome* outcome);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_query_body_height([NativeTypeName("const void *")] void* view, [NativeTypeName("int32_t")] int plane, khaoz_tiles_height_point point, [NativeTypeName("uint8_t")] byte with_walk, float* height, khaoz_tiles_product_outcome* outcome);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_read_colliders([NativeTypeName("khaoz_worldstore_token")] ulong lease, [NativeTypeName("const khaoz_tiles_read_context *")] khaoz_tiles_read_context* context, [NativeTypeName("const khaoz_tiles_collider_options *")] khaoz_tiles_collider_options* options, [NativeTypeName("const khaoz_tiles_collider_buffers *")] khaoz_tiles_collider_buffers* buffers, khaoz_tiles_collider_counts* counts, khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_tiles_read_ground_snapshot([NativeTypeName("khaoz_worldstore_token")] ulong lease, [NativeTypeName("const khaoz_tiles_read_context *")] khaoz_tiles_read_context* context, [NativeTypeName("uint8_t")] byte content_id, [NativeTypeName("const khaoz_tiles_ground_snapshot_buffers *")] khaoz_tiles_ground_snapshot_buffers* buffers, khaoz_tiles_ground_snapshot_counts* counts, khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);

    [NativeTypeName("#define KHAOZ_TILES_NO_TEXT 0xFFFFFFFFu")]
    public const uint KHAOZ_TILES_NO_TEXT = 0xFFFFFFFFU;
}
