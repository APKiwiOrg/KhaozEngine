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

internal static unsafe partial class KhaozNative
{
    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_producers_terrain_chunk([NativeTypeName("khaoz_worldstore_token")] ulong lease, [NativeTypeName("const khaoz_producers_terrain_chunk_desc *")] khaoz_producers_terrain_chunk_desc* desc, [NativeTypeName("const khaoz_producers_terrain_chunk_buffers *")] khaoz_producers_terrain_chunk_buffers* buffers, khaoz_producers_terrain_chunk_result* result);

    [NativeTypeName("#define KHAOZ_PRODUCERS_SPLAT_CHANNELS 5u")]
    public const uint KHAOZ_PRODUCERS_SPLAT_CHANNELS = 5U;

    [NativeTypeName("#define KHAOZ_PRODUCERS_BIOMES 6u")]
    public const uint KHAOZ_PRODUCERS_BIOMES = 6U;
}
