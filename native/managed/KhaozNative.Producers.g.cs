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

internal unsafe partial struct khaoz_producers_tile_ground_buffers
{
    public khaoz_producers_model_vertex* vertices;

    public khaoz_producers_model_vertex* merged_vertices;

    public float* outline_normals;

    [NativeTypeName("uint32_t *")]
    public uint* indices;

    public khaoz_producers_ground_range* ranges;

    [NativeTypeName("uint32_t")]
    public uint vertex_capacity;

    [NativeTypeName("uint32_t")]
    public uint range_capacity;

    [NativeTypeName("uint32_t")]
    public uint vertex_stride;

    [NativeTypeName("uint32_t")]
    public uint range_stride;
}

internal partial struct khaoz_producers_tile_ground_result
{
    [NativeTypeName("uint32_t")]
    public uint vertex_count;

    [NativeTypeName("uint32_t")]
    public uint merged_count;

    [NativeTypeName("uint32_t")]
    public uint range_count;

    [NativeTypeName("uint32_t")]
    public uint reserved0;
}

internal static unsafe partial class KhaozNative
{
    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_producers_terrain_chunk([NativeTypeName("khaoz_worldstore_token")] ulong lease, [NativeTypeName("const khaoz_producers_terrain_chunk_desc *")] khaoz_producers_terrain_chunk_desc* desc, [NativeTypeName("const khaoz_producers_terrain_chunk_buffers *")] khaoz_producers_terrain_chunk_buffers* buffers, khaoz_producers_terrain_chunk_result* result);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_producers_tile_ground([NativeTypeName("khaoz_worldstore_token")] ulong lease, [NativeTypeName("const khaoz_producers_tile_ground_desc *")] khaoz_producers_tile_ground_desc* desc, [NativeTypeName("const khaoz_producers_tile_ground_buffers *")] khaoz_producers_tile_ground_buffers* buffers, khaoz_producers_tile_ground_result* result);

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
}
