using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace KhaozEngine.Native.Interop;

internal enum khaoz_gltf_open_flags
{
    KHAOZ_GLTF_OPEN_FILES = 1,
    KHAOZ_GLTF_OPEN_LOAD_IF_LOCAL = 2,
}

internal enum khaoz_gltf_kind
{
    KHAOZ_GLTF_SCENE = 1,
    KHAOZ_GLTF_GROUPS = 2,
    KHAOZ_GLTF_RIGID_PARTS = 4,
    KHAOZ_GLTF_SKINNED_FLAT = 8,
    KHAOZ_GLTF_SKINNED_PARTS = 16,
    KHAOZ_GLTF_PART_INDICES = 32,
    KHAOZ_GLTF_SKELETON = 64,
    KHAOZ_GLTF_CLIPS = 128,
    KHAOZ_GLTF_NAMED_NODES = 256,
    KHAOZ_GLTF_COVERAGE = 512,
}

internal enum khaoz_gltf_reason
{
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
    KHAOZ_GLTF_REASON_HOST_ALLOCATION = 265,
}

internal enum khaoz_gltf_table
{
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
    KHAOZ_GLTF_TABLE_NONE = unchecked((int)(0xffffffffU)),
}

internal partial struct khaoz_gltf_refusal
{
    [NativeTypeName("uint32_t")]
    public uint reason;

    [NativeTypeName("uint32_t")]
    public uint table;

    [NativeTypeName("uint32_t")]
    public uint index;

    [NativeTypeName("uint32_t")]
    public uint reserved;

    [NativeTypeName("uint64_t")]
    public ulong found;

    [NativeTypeName("uint64_t")]
    public ulong bound;

    [NativeTypeName("uint32_t")]
    public uint part;

    [NativeTypeName("uint32_t")]
    public uint vertex;

    [NativeTypeName("float[4]")]
    public _joints_e__FixedBuffer joints;

    [InlineArray(4)]
    public partial struct _joints_e__FixedBuffer
    {
        public float e0;
    }
}

internal unsafe partial struct khaoz_gltf_file
{
    [NativeTypeName("const uint8_t *")]
    public byte* bytes;

    [NativeTypeName("uint64_t")]
    public ulong length;
}

internal partial struct khaoz_gltf_open_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    public khaoz_gltf_file file;

    [NativeTypeName("uint32_t")]
    public uint flags;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal partial struct khaoz_gltf_range
{
    [NativeTypeName("uint32_t")]
    public uint first;

    [NativeTypeName("uint32_t")]
    public uint count;
}

internal partial struct khaoz_gltf_request
{
    public khaoz_gltf_range path;

    public khaoz_gltf_range uri;

    [NativeTypeName("uint32_t")]
    public uint levels_up;

    [NativeTypeName("uint32_t")]
    public uint table;

    [NativeTypeName("uint32_t")]
    public uint index;
}

internal partial struct khaoz_gltf_request_counts
{
    [NativeTypeName("uint32_t")]
    public uint requests;

    [NativeTypeName("uint32_t")]
    public uint text_bytes;
}

internal enum khaoz_gltf_image_origin
{
    KHAOZ_GLTF_IMAGE_ORIGIN_NONE = 0,
    KHAOZ_GLTF_IMAGE_ORIGIN_BINARY_CHUNK = 1,
    KHAOZ_GLTF_IMAGE_ORIGIN_VIEW = 2,
    KHAOZ_GLTF_IMAGE_ORIGIN_DATA_URI = 3,
    KHAOZ_GLTF_IMAGE_ORIGIN_EXTERNAL = 4,
}

internal enum khaoz_gltf_image_source
{
    KHAOZ_GLTF_IMAGE_SOURCE_NONE = 0,
    KHAOZ_GLTF_IMAGE_SOURCE_MODEL = 1,
    KHAOZ_GLTF_IMAGE_SOURCE_EXTERNAL = 2,
    KHAOZ_GLTF_IMAGE_SOURCE_OWNED = 3,
}

internal unsafe partial struct khaoz_gltf_image
{
    [NativeTypeName("uint32_t")]
    public uint origin;

    [NativeTypeName("uint32_t")]
    public uint source;

    [NativeTypeName("uint32_t")]
    public uint file;

    [NativeTypeName("uint32_t")]
    public uint reserved;

    [NativeTypeName("uint64_t")]
    public ulong offset;

    [NativeTypeName("uint64_t")]
    public ulong length;

    [NativeTypeName("const uint8_t *")]
    public byte* owned;

    [NativeTypeName("const uint8_t *")]
    public byte* uri;

    [NativeTypeName("uint32_t")]
    public uint uri_length;
}

internal enum khaoz_gltf_material_channels
{
    KHAOZ_GLTF_MATERIAL_BASE_COLOR = 1,
    KHAOZ_GLTF_MATERIAL_NORMAL = 2,
    KHAOZ_GLTF_MATERIAL_METALLIC_ROUGHNESS = 4,
    KHAOZ_GLTF_MATERIAL_EMISSIVE = 8,
}

internal partial struct khaoz_gltf_material
{
    [NativeTypeName("uint32_t")]
    public uint base_color;

    [NativeTypeName("uint32_t")]
    public uint normal;

    [NativeTypeName("uint32_t")]
    public uint metallic_roughness;

    [NativeTypeName("uint32_t")]
    public uint emissive;

    public float alpha_cutoff;

    [NativeTypeName("float[3]")]
    public _emissive_factor_e__FixedBuffer emissive_factor;

    [NativeTypeName("float[4]")]
    public _base_color_factor_e__FixedBuffer base_color_factor;

    [NativeTypeName("uint32_t")]
    public uint has_pbr;

    [NativeTypeName("uint32_t")]
    public uint textured;

    [InlineArray(3)]
    public partial struct _emissive_factor_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _base_color_factor_e__FixedBuffer
    {
        public float e0;
    }
}

internal partial struct khaoz_gltf_surface_counts
{
    [NativeTypeName("uint32_t")]
    public uint images;

    [NativeTypeName("uint32_t")]
    public uint materials;

    [NativeTypeName("uint32_t")]
    public uint single_material;
}

internal partial struct khaoz_gltf_vec3
{
    [NativeTypeName("float[3]")]
    public _values_e__FixedBuffer values;

    [InlineArray(3)]
    public partial struct _values_e__FixedBuffer
    {
        public float e0;
    }
}

internal partial struct khaoz_gltf_vec4
{
    [NativeTypeName("float[4]")]
    public _values_e__FixedBuffer values;

    [InlineArray(4)]
    public partial struct _values_e__FixedBuffer
    {
        public float e0;
    }
}

internal partial struct khaoz_gltf_matrix
{
    [NativeTypeName("float[16]")]
    public _values_e__FixedBuffer values;

    [InlineArray(16)]
    public partial struct _values_e__FixedBuffer
    {
        public float e0;
    }
}

internal partial struct khaoz_gltf_vertex
{
    [NativeTypeName("float[3]")]
    public _position_e__FixedBuffer position;

    [NativeTypeName("float[3]")]
    public _normal_e__FixedBuffer normal;

    [NativeTypeName("float[4]")]
    public _color_e__FixedBuffer color;

    [NativeTypeName("float[2]")]
    public _uv_e__FixedBuffer uv;

    [NativeTypeName("float[4]")]
    public _tangent_e__FixedBuffer tangent;

    [InlineArray(3)]
    public partial struct _position_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(3)]
    public partial struct _normal_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _color_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(2)]
    public partial struct _uv_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _tangent_e__FixedBuffer
    {
        public float e0;
    }
}

internal partial struct khaoz_gltf_skinned_vertex
{
    [NativeTypeName("float[3]")]
    public _position_e__FixedBuffer position;

    [NativeTypeName("float[3]")]
    public _normal_e__FixedBuffer normal;

    [NativeTypeName("float[4]")]
    public _color_e__FixedBuffer color;

    [NativeTypeName("float[2]")]
    public _uv_e__FixedBuffer uv;

    [NativeTypeName("float[4]")]
    public _joints_e__FixedBuffer joints;

    [NativeTypeName("float[4]")]
    public _weights_e__FixedBuffer weights;

    [NativeTypeName("float[4]")]
    public _tangent_e__FixedBuffer tangent;

    [InlineArray(3)]
    public partial struct _position_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(3)]
    public partial struct _normal_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _color_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(2)]
    public partial struct _uv_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _joints_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _weights_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _tangent_e__FixedBuffer
    {
        public float e0;
    }
}

internal unsafe partial struct khaoz_gltf_build_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint32_t")]
    public uint kinds;

    [NativeTypeName("uint32_t")]
    public uint fused;

    [NativeTypeName("uint32_t")]
    public uint sse_inverse;

    [NativeTypeName("uint32_t")]
    public uint base_color_count;

    [NativeTypeName("const khaoz_gltf_vec4 *")]
    public khaoz_gltf_vec4* base_colors;
}

internal partial struct khaoz_gltf_part
{
    [NativeTypeName("uint32_t")]
    public uint kind;

    [NativeTypeName("uint32_t")]
    public uint material;

    public khaoz_gltf_range vertices;

    public khaoz_gltf_range indices;
}

internal partial struct khaoz_gltf_rig
{
    [NativeTypeName("uint32_t")]
    public uint kind;

    public khaoz_gltf_range nodes;

    public khaoz_gltf_range joint_to_node;

    public khaoz_gltf_range matrices;
}

internal partial struct khaoz_gltf_clip
{
    public khaoz_gltf_range name;

    public float duration;

    public khaoz_gltf_range tracks;

    public khaoz_gltf_range times;

    public khaoz_gltf_range vectors;

    public khaoz_gltf_range quaternions;
}

internal partial struct khaoz_gltf_named_node
{
    public khaoz_gltf_range name;

    public khaoz_gltf_matrix world;
}

internal partial struct khaoz_gltf_coverage_use
{
    [NativeTypeName("uint32_t")]
    public uint mesh;

    [NativeTypeName("uint32_t")]
    public uint primitive;

    [NativeTypeName("int32_t")]
    public int node;

    [NativeTypeName("uint32_t")]
    public uint part;

    [NativeTypeName("uint32_t")]
    public uint first_element;

    [NativeTypeName("uint32_t")]
    public uint element_count;

    [NativeTypeName("uint32_t")]
    public uint first_triangle;

    [NativeTypeName("uint32_t")]
    public uint triangle_count;
}

internal partial struct khaoz_gltf_coverage_occurrence
{
    [NativeTypeName("uint32_t")]
    public uint mesh;

    [NativeTypeName("int32_t")]
    public int node;

    public khaoz_gltf_matrix world;
}

internal partial struct khaoz_gltf_coverage_influence
{
    public khaoz_gltf_vec4 joints;

    public khaoz_gltf_vec4 weights;
}

internal partial struct khaoz_gltf_coverage_material
{
    [NativeTypeName("uint32_t")]
    public uint material;

    [NativeTypeName("uint32_t")]
    public uint opaque;
}

internal partial struct khaoz_gltf_coverage
{
    [NativeTypeName("uint32_t")]
    public uint kind;

    public khaoz_gltf_range uses;

    public khaoz_gltf_range rigid_corner_indices;

    public khaoz_gltf_range skin_influences;

    public khaoz_gltf_range occurrences;

    public khaoz_gltf_range materials;
}

internal partial struct khaoz_gltf_counts
{
    [NativeTypeName("uint32_t")]
    public uint vertices;

    [NativeTypeName("uint32_t")]
    public uint skinned_vertices;

    [NativeTypeName("uint32_t")]
    public uint indices;

    [NativeTypeName("uint32_t")]
    public uint parts;

    [NativeTypeName("uint32_t")]
    public uint rigs;

    [NativeTypeName("uint32_t")]
    public uint parents;

    [NativeTypeName("uint32_t")]
    public uint rest_poses;

    [NativeTypeName("uint32_t")]
    public uint logical_nodes;

    [NativeTypeName("uint32_t")]
    public uint joint_to_node;

    [NativeTypeName("uint32_t")]
    public uint node_names;

    [NativeTypeName("uint32_t")]
    public uint inverse_binds;

    [NativeTypeName("uint32_t")]
    public uint rest_worlds;

    [NativeTypeName("uint32_t")]
    public uint clips;

    [NativeTypeName("uint32_t")]
    public uint tracks;

    [NativeTypeName("uint32_t")]
    public uint times;

    [NativeTypeName("uint32_t")]
    public uint vectors;

    [NativeTypeName("uint32_t")]
    public uint quaternions;

    [NativeTypeName("uint32_t")]
    public uint named_nodes;

    [NativeTypeName("uint32_t")]
    public uint coverage;

    [NativeTypeName("uint32_t")]
    public uint coverage_uses;

    [NativeTypeName("uint32_t")]
    public uint rigid_corner_indices;

    [NativeTypeName("uint32_t")]
    public uint skin_influences;

    [NativeTypeName("uint32_t")]
    public uint coverage_occurrences;

    [NativeTypeName("uint32_t")]
    public uint coverage_materials;

    [NativeTypeName("uint32_t")]
    public uint text_bytes;
}

internal unsafe partial struct khaoz_gltf_buffers
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    public khaoz_gltf_counts capacity;

    public khaoz_gltf_vertex* vertices;

    public khaoz_gltf_skinned_vertex* skinned_vertices;

    [NativeTypeName("uint32_t *")]
    public uint* indices;

    public khaoz_gltf_part* parts;

    public khaoz_gltf_rig* rigs;

    [NativeTypeName("int32_t *")]
    public int* parents;

    public khaoz_animation_pose* rest_poses;

    [NativeTypeName("uint32_t *")]
    public uint* logical_nodes;

    [NativeTypeName("uint32_t *")]
    public uint* joint_to_node;

    public khaoz_gltf_range* node_names;

    public khaoz_gltf_matrix* inverse_binds;

    public khaoz_gltf_matrix* rest_worlds;

    public khaoz_gltf_clip* clips;

    public khaoz_animation_track* tracks;

    public float* times;

    public khaoz_gltf_vec3* vectors;

    public khaoz_gltf_vec4* quaternions;

    public khaoz_gltf_named_node* named_nodes;

    public khaoz_gltf_coverage* coverage;

    public khaoz_gltf_coverage_use* coverage_uses;

    [NativeTypeName("uint32_t *")]
    public uint* rigid_corner_indices;

    public khaoz_gltf_coverage_influence* skin_influences;

    public khaoz_gltf_coverage_occurrence* coverage_occurrences;

    public khaoz_gltf_coverage_material* coverage_materials;

    [NativeTypeName("uint8_t *")]
    public byte* text_bytes;
}

internal static unsafe partial class KhaozNative
{
    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gltf_open([NativeTypeName("const khaoz_gltf_open_desc *")] khaoz_gltf_open_desc* desc, [NativeTypeName("khaoz_gltf_token *")] ulong* doc, khaoz_gltf_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gltf_requests([NativeTypeName("khaoz_gltf_token")] ulong doc, khaoz_gltf_request* rows, [NativeTypeName("uint32_t")] uint capacity, [NativeTypeName("uint8_t *")] byte* text, [NativeTypeName("uint32_t")] uint text_capacity, khaoz_gltf_request_counts* counts, khaoz_gltf_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gltf_load([NativeTypeName("khaoz_gltf_token")] ulong doc, [NativeTypeName("const khaoz_gltf_file *")] khaoz_gltf_file* files, [NativeTypeName("uint32_t")] uint count, khaoz_gltf_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gltf_surfaces([NativeTypeName("khaoz_gltf_token")] ulong doc, khaoz_gltf_image* images, [NativeTypeName("uint32_t")] uint image_capacity, khaoz_gltf_material* materials, [NativeTypeName("uint32_t")] uint material_capacity, khaoz_gltf_surface_counts* counts, khaoz_gltf_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gltf_build([NativeTypeName("khaoz_gltf_token")] ulong doc, [NativeTypeName("const khaoz_gltf_build_desc *")] khaoz_gltf_build_desc* desc, khaoz_gltf_counts* counts, khaoz_gltf_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gltf_read([NativeTypeName("khaoz_gltf_token")] ulong doc, [NativeTypeName("const khaoz_gltf_buffers *")] khaoz_gltf_buffers* buffers, khaoz_gltf_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gltf_release([NativeTypeName("khaoz_gltf_token")] ulong doc, khaoz_gltf_refusal* refusal);

    [NativeTypeName("#define KHAOZ_GLTF_DESCRIPTOR_VERSION 1u")]
    public const uint KHAOZ_GLTF_DESCRIPTOR_VERSION = 1U;

    [NativeTypeName("#define KHAOZ_GLTF_NONE 0xffffffffu")]
    public const uint KHAOZ_GLTF_NONE = 0xffffffffU;

    [NativeTypeName("#define KHAOZ_GLTF_MAX_FILE_BYTES 268435456u")]
    public const uint KHAOZ_GLTF_MAX_FILE_BYTES = 268435456U;

    [NativeTypeName("#define KHAOZ_GLTF_MAX_EXTERNAL_BYTES 536870912u")]
    public const uint KHAOZ_GLTF_MAX_EXTERNAL_BYTES = 536870912U;
}
