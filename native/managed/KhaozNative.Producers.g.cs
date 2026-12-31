using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace KhaozEngine.Native.Interop;

internal partial struct khaoz_producers_model_vertex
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

internal partial struct khaoz_producers_splat_weights
{
    public float grass;

    public float dirt;

    public float rock;

    public float sand;

    public float snow;
}

internal partial struct khaoz_producers_rgb
{
    public float r;

    public float g;

    public float b;
}

internal partial struct khaoz_producers_splat_bias
{
    public float dirt;

    public float rock;

    public float sand;

    public float snow;
}

internal partial struct khaoz_producers_terrain_chunk_desc
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;

    [NativeTypeName("int32_t")]
    public int cell_x;

    [NativeTypeName("int32_t")]
    public int cell_z;

    public float metres_per_cell;

    [NativeTypeName("uint32_t")]
    public uint resolution;

    public float skirt_depth;

    public float snow_line;

    [NativeTypeName("khaoz_producers_rgb[5]")]
    public _ramp_e__FixedBuffer ramp;

    [NativeTypeName("khaoz_producers_splat_bias[6]")]
    public _biome_bias_e__FixedBuffer biome_bias;

    [InlineArray(5)]
    public partial struct _ramp_e__FixedBuffer
    {
        public khaoz_producers_rgb e0;
    }

    [InlineArray(6)]
    public partial struct _biome_bias_e__FixedBuffer
    {
        public khaoz_producers_splat_bias e0;
    }
}

internal unsafe partial struct khaoz_producers_terrain_chunk_buffers
{
    public khaoz_producers_model_vertex* vertices;

    public khaoz_producers_model_vertex* packed_vertices;

    public khaoz_producers_splat_weights* weights;

    [NativeTypeName("uint8_t *")]
    public byte* biomes;

    [NativeTypeName("uint32_t *")]
    public uint* indices;

    [NativeTypeName("uint32_t")]
    public uint vertex_capacity;

    [NativeTypeName("uint32_t")]
    public uint biome_capacity;

    [NativeTypeName("uint32_t")]
    public uint index_capacity;

    [NativeTypeName("uint32_t")]
    public uint vertex_stride;

    [NativeTypeName("uint32_t")]
    public uint weight_stride;

    [NativeTypeName("uint32_t")]
    public uint reserved0;
}

internal partial struct khaoz_producers_terrain_chunk_result
{
    [NativeTypeName("uint32_t")]
    public uint vertex_count;

    [NativeTypeName("uint32_t")]
    public uint surface_vertex_count;

    [NativeTypeName("uint32_t")]
    public uint index_count;

    [NativeTypeName("uint32_t")]
    public uint reserved0;

    [NativeTypeName("float[3]")]
    public _bounds_min_e__FixedBuffer bounds_min;

    [NativeTypeName("float[3]")]
    public _bounds_max_e__FixedBuffer bounds_max;

    [InlineArray(3)]
    public partial struct _bounds_min_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(3)]
    public partial struct _bounds_max_e__FixedBuffer
    {
        public float e0;
    }
}

internal partial struct khaoz_producers_material_slot
{
    [NativeTypeName("uint16_t")]
    public ushort material;

    [NativeTypeName("uint16_t")]
    public ushort reserved0;

    [NativeTypeName("int32_t")]
    public int slot;
}

internal partial struct khaoz_producers_ground_range
{
    [NativeTypeName("uint32_t")]
    public uint first;

    [NativeTypeName("uint32_t")]
    public uint count;

    [NativeTypeName("uint32_t")]
    public uint flags;
}

internal unsafe partial struct khaoz_producers_tile_ground_desc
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

    [NativeTypeName("uint32_t")]
    public uint flags;

    public float jitter_amplitude;

    public float feather_width_metres;

    [NativeTypeName("const khaoz_producers_material_slot *")]
    public khaoz_producers_material_slot* slots;

    [NativeTypeName("uint32_t")]
    public uint slot_count;

    [NativeTypeName("uint32_t")]
    public uint reserved0;
}

internal unsafe partial struct khaoz_producers_tile_ground_result
{
    [NativeTypeName("khaoz_producers_token")]
    public ulong token;

    [NativeTypeName("const khaoz_producers_model_vertex *")]
    public khaoz_producers_model_vertex* vertices;

    [NativeTypeName("const khaoz_producers_model_vertex *")]
    public khaoz_producers_model_vertex* merged_vertices;

    [NativeTypeName("const float *")]
    public float* outline_normals;

    [NativeTypeName("const uint32_t *")]
    public uint* indices;

    [NativeTypeName("const khaoz_producers_ground_range *")]
    public khaoz_producers_ground_range* ranges;

    [NativeTypeName("uint32_t")]
    public uint vertex_count;

    [NativeTypeName("uint32_t")]
    public uint merged_count;

    [NativeTypeName("uint32_t")]
    public uint range_count;

    [NativeTypeName("uint32_t")]
    public uint reserved0;
}

internal partial struct khaoz_producers_text_range
{
    [NativeTypeName("uint32_t")]
    public uint offset;

    [NativeTypeName("uint32_t")]
    public uint count;
}

internal partial struct khaoz_producers_interiors_state
{
    [NativeTypeName("uint64_t")]
    public ulong generation;

    [NativeTypeName("uint32_t")]
    public uint flags;

    [NativeTypeName("uint32_t")]
    public uint reserved0;
}

internal unsafe partial struct khaoz_producers_interior_meshes_result
{
    [NativeTypeName("khaoz_producers_token")]
    public ulong token;

    [NativeTypeName("const khaoz_producers_text_range *")]
    public khaoz_producers_text_range* names;

    [NativeTypeName("const uint16_t *")]
    public ushort* text;

    [NativeTypeName("uint32_t")]
    public uint name_count;

    [NativeTypeName("uint32_t")]
    public uint text_count;
}

internal partial struct khaoz_producers_interior_mesh
{
    [NativeTypeName("uint32_t")]
    public uint first_position;

    [NativeTypeName("uint32_t")]
    public uint position_count;

    [NativeTypeName("uint32_t")]
    public uint first_index;

    [NativeTypeName("uint32_t")]
    public uint index_count;
}

internal unsafe partial struct khaoz_producers_tile_interiors_desc
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;

    public float window_min_x;

    public float window_min_z;

    public float cell_metres;

    [NativeTypeName("int32_t")]
    public int cells;

    [NativeTypeName("uint32_t")]
    public uint fused_transforms;

    [NativeTypeName("uint32_t")]
    public uint mesh_count;

    [NativeTypeName("const khaoz_producers_interior_mesh *")]
    public khaoz_producers_interior_mesh* meshes;

    [NativeTypeName("const float *")]
    public float* positions;

    [NativeTypeName("const int32_t *")]
    public int* indices;

    [NativeTypeName("uint32_t")]
    public uint position_count;

    [NativeTypeName("uint32_t")]
    public uint index_count;
}

internal partial struct khaoz_producers_interior_issue
{
    [NativeTypeName("uint32_t")]
    public uint kind;

    [NativeTypeName("uint32_t")]
    public uint reason;

    [NativeTypeName("int64_t")]
    public long object_id;

    [NativeTypeName("int32_t")]
    public int x;

    [NativeTypeName("int32_t")]
    public int z;

    [NativeTypeName("int32_t")]
    public int plane;

    [NativeTypeName("int32_t")]
    public int width;

    [NativeTypeName("int32_t")]
    public int height;

    [NativeTypeName("int32_t")]
    public int top_plane;

    public khaoz_producers_text_range archetype;

    [NativeTypeName("uint32_t")]
    public uint mesh;

    public float lowest;

    public float highest;

    [NativeTypeName("uint32_t")]
    public uint reserved0;
}

internal unsafe partial struct khaoz_producers_tile_interiors_result
{
    [NativeTypeName("khaoz_producers_token")]
    public ulong token;

    [NativeTypeName("const uint8_t *")]
    public byte* texels;

    [NativeTypeName("const khaoz_producers_interior_issue *")]
    public khaoz_producers_interior_issue* issues;

    [NativeTypeName("const uint16_t *")]
    public ushort* text;

    [NativeTypeName("uint32_t")]
    public uint texel_bytes;

    [NativeTypeName("uint32_t")]
    public uint issue_count;

    [NativeTypeName("uint32_t")]
    public uint text_count;

    public float base_y;

    public float step_y;

    [NativeTypeName("int32_t")]
    public int merged_cells;

    [NativeTypeName("int32_t")]
    public int out_of_range_cells;

    [NativeTypeName("uint32_t")]
    public uint reserved0;
}

internal partial struct khaoz_producers_cover_plant
{
    [NativeTypeName("float[16]")]
    public _transform_e__FixedBuffer transform;

    [NativeTypeName("float[3]")]
    public _position_e__FixedBuffer position;

    public float rank;

    [NativeTypeName("uint32_t")]
    public uint model;

    [NativeTypeName("uint32_t")]
    public uint reserved0;

    [InlineArray(16)]
    public partial struct _transform_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(3)]
    public partial struct _position_e__FixedBuffer
    {
        public float e0;
    }
}

internal partial struct khaoz_producers_ground_cover_desc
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

    [NativeTypeName("uint32_t")]
    public uint flags;

    [NativeTypeName("uint32_t")]
    public uint reserved0;
}

internal unsafe partial struct khaoz_producers_ground_cover_result
{
    [NativeTypeName("khaoz_producers_token")]
    public ulong token;

    [NativeTypeName("const khaoz_producers_cover_plant *")]
    public khaoz_producers_cover_plant* plants;

    [NativeTypeName("const khaoz_producers_text_range *")]
    public khaoz_producers_text_range* models;

    [NativeTypeName("const uint16_t *")]
    public ushort* text;

    [NativeTypeName("uint32_t")]
    public uint plant_count;

    [NativeTypeName("uint32_t")]
    public uint model_count;

    [NativeTypeName("uint32_t")]
    public uint text_length;

    [NativeTypeName("uint32_t")]
    public uint reserved0;
}

internal enum khaoz_producers_foliage_mesh_state
{
    KHAOZ_PRODUCERS_FOLIAGE_MESH_PRESENT = 0,
    KHAOZ_PRODUCERS_FOLIAGE_MESH_ABSENT = 1,
    KHAOZ_PRODUCERS_FOLIAGE_MESH_UNUSABLE = 2,
}

internal partial struct khaoz_producers_foliage_mesh
{
    [NativeTypeName("int64_t")]
    public long order;

    [NativeTypeName("int32_t")]
    public int index;

    [NativeTypeName("int32_t")]
    public int generation;

    [NativeTypeName("float[3]")]
    public _bounds_min_e__FixedBuffer bounds_min;

    [NativeTypeName("float[3]")]
    public _bounds_max_e__FixedBuffer bounds_max;

    public float alpha_cutoff;

    [NativeTypeName("uint32_t")]
    public uint state;

    [InlineArray(3)]
    public partial struct _bounds_min_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(3)]
    public partial struct _bounds_max_e__FixedBuffer
    {
        public float e0;
    }
}

internal partial struct khaoz_producers_foliage_instance
{
    [NativeTypeName("float[16]")]
    public _transform_e__FixedBuffer transform;

    [NativeTypeName("float[4]")]
    public _motion_e__FixedBuffer motion;

    public float rank;

    [NativeTypeName("uint32_t")]
    public uint mesh;

    [NativeTypeName("uint32_t")]
    public uint casts_shadows;

    [NativeTypeName("uint32_t")]
    public uint reserved0;

    [InlineArray(16)]
    public partial struct _transform_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _motion_e__FixedBuffer
    {
        public float e0;
    }
}

internal partial struct khaoz_producers_foliage_packed
{
    [NativeTypeName("float[16]")]
    public _model_e__FixedBuffer model;

    [NativeTypeName("float[4]")]
    public _parameters_e__FixedBuffer parameters;

    [NativeTypeName("float[4]")]
    public _motion_e__FixedBuffer motion;

    [InlineArray(16)]
    public partial struct _model_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _parameters_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _motion_e__FixedBuffer
    {
        public float e0;
    }
}

internal enum khaoz_producers_foliage_patch_flags
{
    KHAOZ_PRODUCERS_FOLIAGE_PATCH_CASTS_SHADOWS = 1,
    KHAOZ_PRODUCERS_FOLIAGE_PATCH_CUSTOM_MOTION = 2,
}

internal partial struct khaoz_producers_foliage_patch
{
    [NativeTypeName("uint32_t")]
    public uint mesh;

    [NativeTypeName("uint32_t")]
    public uint first_instance;

    [NativeTypeName("uint32_t")]
    public uint instance_count;

    [NativeTypeName("uint32_t")]
    public uint flags;

    [NativeTypeName("float[3]")]
    public _bounds_min_e__FixedBuffer bounds_min;

    [NativeTypeName("float[3]")]
    public _bounds_max_e__FixedBuffer bounds_max;

    [NativeTypeName("float[2]")]
    public _root_min_e__FixedBuffer root_min;

    [NativeTypeName("float[2]")]
    public _root_max_e__FixedBuffer root_max;

    public float max_height;

    public float lean_height;

    public float shiver_height;

    public float wind_scale_height;

    [InlineArray(3)]
    public partial struct _bounds_min_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(3)]
    public partial struct _bounds_max_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(2)]
    public partial struct _root_min_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(2)]
    public partial struct _root_max_e__FixedBuffer
    {
        public float e0;
    }
}

internal unsafe partial struct khaoz_producers_foliage_desc
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;

    public double anchor_x;

    public double anchor_z;

    public float patch_size;

    [NativeTypeName("uint32_t")]
    public uint instance_count;

    [NativeTypeName("uint32_t")]
    public uint instance_stride;

    [NativeTypeName("uint32_t")]
    public uint mesh_count;

    [NativeTypeName("uint32_t")]
    public uint mesh_stride;

    [NativeTypeName("uint32_t")]
    public uint reserved0;

    [NativeTypeName("const khaoz_producers_foliage_instance *")]
    public khaoz_producers_foliage_instance* instances;

    [NativeTypeName("const khaoz_producers_foliage_mesh *")]
    public khaoz_producers_foliage_mesh* meshes;

    [NativeTypeName("const float *")]
    public float* roots;
}

internal unsafe partial struct khaoz_producers_foliage_buffers
{
    public khaoz_producers_foliage_packed* packed;

    [NativeTypeName("uint32_t *")]
    public uint* input_order;

    public khaoz_producers_foliage_patch* patches;

    [NativeTypeName("uint32_t")]
    public uint instance_capacity;

    [NativeTypeName("uint32_t")]
    public uint patch_capacity;

    [NativeTypeName("uint32_t")]
    public uint instance_stride;

    [NativeTypeName("uint32_t")]
    public uint patch_stride;
}

internal partial struct khaoz_producers_foliage_result
{
    [NativeTypeName("uint32_t")]
    public uint instance_count;

    [NativeTypeName("uint32_t")]
    public uint patch_count;
}

internal enum khaoz_producers_foliage_reason
{
    KHAOZ_PRODUCERS_FOLIAGE_REASON_NONE = 0,
    KHAOZ_PRODUCERS_FOLIAGE_REASON_RANK = 1,
    KHAOZ_PRODUCERS_FOLIAGE_REASON_NOT_AFFINE = 2,
    KHAOZ_PRODUCERS_FOLIAGE_REASON_SINGULAR = 3,
    KHAOZ_PRODUCERS_FOLIAGE_REASON_MESH_UNUSABLE = 4,
    KHAOZ_PRODUCERS_FOLIAGE_REASON_MESH_BOUNDS = 5,
    KHAOZ_PRODUCERS_FOLIAGE_REASON_WORLD_BOUNDS = 6,
    KHAOZ_PRODUCERS_FOLIAGE_REASON_WORLD_HEIGHT = 7,
    KHAOZ_PRODUCERS_FOLIAGE_REASON_MODEL_MISSING = 8,
    KHAOZ_PRODUCERS_FOLIAGE_REASON_MESH_INDEX = 9,
    KHAOZ_PRODUCERS_FOLIAGE_REASON_MESH_ABSENT = 10,
}

internal partial struct khaoz_producers_foliage_refusal
{
    [NativeTypeName("uint32_t")]
    public uint reason;

    [NativeTypeName("uint32_t")]
    public uint instance;
}

internal unsafe partial struct khaoz_producers_window_plant_model
{
    [NativeTypeName("const uint32_t *")]
    public uint* parts;

    [NativeTypeName("float[4]")]
    public _motion_e__FixedBuffer motion;

    [NativeTypeName("uint32_t")]
    public uint part_count;

    [NativeTypeName("uint32_t")]
    public uint casts_shadows;

    [InlineArray(4)]
    public partial struct _motion_e__FixedBuffer
    {
        public float e0;
    }
}

internal unsafe partial struct khaoz_producers_window_plants_desc
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;

    [NativeTypeName("uint32_t")]
    public uint chunk;

    public float patch_size;

    [NativeTypeName("uint32_t")]
    public uint model_count;

    [NativeTypeName("uint32_t")]
    public uint model_stride;

    [NativeTypeName("uint32_t")]
    public uint mesh_count;

    [NativeTypeName("uint32_t")]
    public uint mesh_stride;

    [NativeTypeName("const khaoz_producers_window_plant_model *")]
    public khaoz_producers_window_plant_model* models;

    [NativeTypeName("const khaoz_producers_foliage_mesh *")]
    public khaoz_producers_foliage_mesh* meshes;
}

internal partial struct khaoz_producers_window_plant_refusal
{
    [NativeTypeName("uint32_t")]
    public uint reason;

    [NativeTypeName("uint32_t")]
    public uint row;

    [NativeTypeName("uint32_t")]
    public uint part;
}

internal unsafe partial struct khaoz_producers_window_plants_result
{
    [NativeTypeName("khaoz_producers_token")]
    public ulong token;

    [NativeTypeName("const khaoz_producers_foliage_packed *")]
    public khaoz_producers_foliage_packed* packed;

    [NativeTypeName("const khaoz_producers_foliage_patch *")]
    public khaoz_producers_foliage_patch* patches;

    [NativeTypeName("int64_t[3]")]
    public _anchor_e__FixedBuffer anchor;

    [NativeTypeName("uint32_t")]
    public uint instance_count;

    [NativeTypeName("uint32_t")]
    public uint patch_count;

    public khaoz_producers_window_plant_refusal refusal;

    [NativeTypeName("uint32_t")]
    public uint reserved0;

    [InlineArray(3)]
    public partial struct _anchor_e__FixedBuffer
    {
        public long e0;
    }
}

internal partial struct khaoz_producers_prop_placement
{
    [NativeTypeName("float[3]")]
    public _position_e__FixedBuffer position;

    public float scale;

    public float yaw;

    [NativeTypeName("uint32_t")]
    public uint mesh;

    [InlineArray(3)]
    public partial struct _position_e__FixedBuffer
    {
        public float e0;
    }
}

internal unsafe partial struct khaoz_producers_prop_mesh
{
    [NativeTypeName("const khaoz_producers_model_vertex *")]
    public khaoz_producers_model_vertex* vertices;

    [NativeTypeName("const uint32_t *")]
    public uint* indices;

    [NativeTypeName("uint32_t")]
    public uint vertex_count;

    [NativeTypeName("uint32_t")]
    public uint index_count;
}

internal unsafe partial struct khaoz_producers_prop_cluster_desc
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;

    [NativeTypeName("const khaoz_producers_prop_placement *")]
    public khaoz_producers_prop_placement* placements;

    [NativeTypeName("const khaoz_producers_prop_mesh *")]
    public khaoz_producers_prop_mesh* meshes;

    [NativeTypeName("uint32_t")]
    public uint placement_count;

    [NativeTypeName("uint32_t")]
    public uint mesh_count;

    [NativeTypeName("uint32_t")]
    public uint placement_stride;

    [NativeTypeName("uint32_t")]
    public uint mesh_stride;

    [NativeTypeName("uint32_t")]
    public uint vertex_stride;

    public float cell;
}

internal unsafe partial struct khaoz_producers_prop_cluster_result
{
    [NativeTypeName("khaoz_producers_token")]
    public ulong token;

    [NativeTypeName("const khaoz_producers_model_vertex *")]
    public khaoz_producers_model_vertex* vertices;

    [NativeTypeName("const float *")]
    public float* outline_normals;

    [NativeTypeName("const void *")]
    public void* indices;

    [NativeTypeName("uint32_t")]
    public uint vertex_count;

    [NativeTypeName("uint32_t")]
    public uint index_count;

    [NativeTypeName("uint32_t")]
    public uint index_bytes;

    [NativeTypeName("uint32_t")]
    public uint flags;

    [NativeTypeName("uint64_t")]
    public ulong dropped_corners;

    [NativeTypeName("float[3]")]
    public _bounds_min_e__FixedBuffer bounds_min;

    [NativeTypeName("float[3]")]
    public _bounds_max_e__FixedBuffer bounds_max;

    [InlineArray(3)]
    public partial struct _bounds_min_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(3)]
    public partial struct _bounds_max_e__FixedBuffer
    {
        public float e0;
    }
}

internal static unsafe partial class KhaozNative
{
    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_producers_release([NativeTypeName("khaoz_producers_token")] ulong token);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_producers_terrain_chunk([NativeTypeName("khaoz_worldstore_token")] ulong lease, [NativeTypeName("const khaoz_producers_terrain_chunk_desc *")] khaoz_producers_terrain_chunk_desc* desc, [NativeTypeName("const khaoz_producers_terrain_chunk_buffers *")] khaoz_producers_terrain_chunk_buffers* buffers, khaoz_producers_terrain_chunk_result* result);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_producers_tile_ground([NativeTypeName("khaoz_worldstore_token")] ulong lease, [NativeTypeName("const khaoz_producers_tile_ground_desc *")] khaoz_producers_tile_ground_desc* desc, khaoz_producers_tile_ground_result* result);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_producers_tile_interiors_generation([NativeTypeName("khaoz_worldstore_token")] ulong lease, [NativeTypeName("const khaoz_tiles_read_context *")] khaoz_tiles_read_context* context, khaoz_producers_interiors_state* state);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_producers_tile_interiors_meshes([NativeTypeName("khaoz_worldstore_token")] ulong lease, [NativeTypeName("const khaoz_tiles_read_context *")] khaoz_tiles_read_context* context, khaoz_producers_interior_meshes_result* result);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_producers_tile_interiors([NativeTypeName("khaoz_producers_token")] ulong interiors, [NativeTypeName("const khaoz_producers_tile_interiors_desc *")] khaoz_producers_tile_interiors_desc* desc, khaoz_producers_tile_interiors_result* result);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_producers_ground_cover([NativeTypeName("khaoz_worldstore_token")] ulong lease, [NativeTypeName("const khaoz_producers_ground_cover_desc *")] khaoz_producers_ground_cover_desc* desc, khaoz_producers_ground_cover_result* result);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_producers_foliage_patches([NativeTypeName("const khaoz_producers_foliage_desc *")] khaoz_producers_foliage_desc* desc, [NativeTypeName("const khaoz_producers_foliage_buffers *")] khaoz_producers_foliage_buffers* buffers, khaoz_producers_foliage_result* result, khaoz_producers_foliage_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_producers_window_plants([NativeTypeName("uint64_t")] ulong window, [NativeTypeName("const khaoz_producers_window_plants_desc *")] khaoz_producers_window_plants_desc* desc, khaoz_producers_window_plants_result* result);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_producers_prop_cluster([NativeTypeName("const khaoz_producers_prop_cluster_desc *")] khaoz_producers_prop_cluster_desc* desc, khaoz_producers_prop_cluster_result* result);

    [NativeTypeName("#define KHAOZ_PRODUCERS_SPLAT_CHANNELS 5u")]
    public const uint KHAOZ_PRODUCERS_SPLAT_CHANNELS = 5U;

    [NativeTypeName("#define KHAOZ_PRODUCERS_BIOMES 6u")]
    public const uint KHAOZ_PRODUCERS_BIOMES = 6U;

    [NativeTypeName("#define KHAOZ_PRODUCERS_TILE_GROUND_COARSE 1u")]
    public const uint KHAOZ_PRODUCERS_TILE_GROUND_COARSE = 1U;

    [NativeTypeName("#define KHAOZ_PRODUCERS_TILE_GROUND_SMOOTH_NORMALS 2u")]
    public const uint KHAOZ_PRODUCERS_TILE_GROUND_SMOOTH_NORMALS = 2U;

    [NativeTypeName("#define KHAOZ_PRODUCERS_RANGE_DRAWN 1u")]
    public const uint KHAOZ_PRODUCERS_RANGE_DRAWN = 1U;

    [NativeTypeName("#define KHAOZ_PRODUCERS_RANGE_SOUTH 1u")]
    public const uint KHAOZ_PRODUCERS_RANGE_SOUTH = 1U;

    [NativeTypeName("#define KHAOZ_PRODUCERS_RANGE_EAST 2u")]
    public const uint KHAOZ_PRODUCERS_RANGE_EAST = 2U;

    [NativeTypeName("#define KHAOZ_PRODUCERS_RANGE_NORTH 4u")]
    public const uint KHAOZ_PRODUCERS_RANGE_NORTH = 4U;

    [NativeTypeName("#define KHAOZ_PRODUCERS_RANGE_WEST 8u")]
    public const uint KHAOZ_PRODUCERS_RANGE_WEST = 8U;

    [NativeTypeName("#define KHAOZ_PRODUCERS_RANGE_COMPATIBLE 16u")]
    public const uint KHAOZ_PRODUCERS_RANGE_COMPATIBLE = 16U;

    [NativeTypeName("#define KHAOZ_PRODUCERS_RANGE_TILE_SHIFT 16u")]
    public const uint KHAOZ_PRODUCERS_RANGE_TILE_SHIFT = 16U;

    [NativeTypeName("#define KHAOZ_PRODUCERS_INTERIORS_MANAGED_ONLY 1u")]
    public const uint KHAOZ_PRODUCERS_INTERIORS_MANAGED_ONLY = 1U;

    [NativeTypeName("#define KHAOZ_PRODUCERS_INTERIOR_DIAGONAL_WALL 1u")]
    public const uint KHAOZ_PRODUCERS_INTERIOR_DIAGONAL_WALL = 1U;

    [NativeTypeName("#define KHAOZ_PRODUCERS_INTERIOR_WALL_INNER_EDGE 2u")]
    public const uint KHAOZ_PRODUCERS_INTERIOR_WALL_INNER_EDGE = 2U;

    [NativeTypeName("#define KHAOZ_PRODUCERS_INTERIOR_ROOF_MESH 3u")]
    public const uint KHAOZ_PRODUCERS_INTERIOR_ROOF_MESH = 3U;

    [NativeTypeName("#define KHAOZ_PRODUCERS_INTERIOR_STEP 4u")]
    public const uint KHAOZ_PRODUCERS_INTERIOR_STEP = 4U;

    [NativeTypeName("#define KHAOZ_PRODUCERS_INTERIOR_ROOM_LEFT_OUT 5u")]
    public const uint KHAOZ_PRODUCERS_INTERIOR_ROOM_LEFT_OUT = 5U;

    [NativeTypeName("#define KHAOZ_PRODUCERS_ROOF_NOT_GIVEN 1u")]
    public const uint KHAOZ_PRODUCERS_ROOF_NOT_GIVEN = 1U;

    [NativeTypeName("#define KHAOZ_PRODUCERS_ROOF_REFUSED 2u")]
    public const uint KHAOZ_PRODUCERS_ROOF_REFUSED = 2U;

    [NativeTypeName("#define KHAOZ_PRODUCERS_ROOF_PITCH 3u")]
    public const uint KHAOZ_PRODUCERS_ROOF_PITCH = 3U;

    [NativeTypeName("#define KHAOZ_PRODUCERS_ROOF_TOO_MANY_SAMPLES 4u")]
    public const uint KHAOZ_PRODUCERS_ROOF_TOO_MANY_SAMPLES = 4U;

    [NativeTypeName("#define KHAOZ_PRODUCERS_ROOF_NOT_FINITE 5u")]
    public const uint KHAOZ_PRODUCERS_ROOF_NOT_FINITE = 5U;

    [NativeTypeName("#define KHAOZ_PRODUCERS_ROOM_CEILING_BELOW_FLOOR 1u")]
    public const uint KHAOZ_PRODUCERS_ROOM_CEILING_BELOW_FLOOR = 1U;

    [NativeTypeName("#define KHAOZ_PRODUCERS_ROOM_FLAT 2u")]
    public const uint KHAOZ_PRODUCERS_ROOM_FLAT = 2U;

    [NativeTypeName("#define KHAOZ_PRODUCERS_GROUND_COVER_SMOOTH_NORMALS 1u")]
    public const uint KHAOZ_PRODUCERS_GROUND_COVER_SMOOTH_NORMALS = 1U;

    [NativeTypeName("#define KHAOZ_PRODUCERS_GROUND_COVER_CHECK_ONLY 2u")]
    public const uint KHAOZ_PRODUCERS_GROUND_COVER_CHECK_ONLY = 2U;

    [NativeTypeName("#define KHAOZ_PRODUCERS_PROP_CLUSTER_FINITE 1u")]
    public const uint KHAOZ_PRODUCERS_PROP_CLUSTER_FINITE = 1U;
}
