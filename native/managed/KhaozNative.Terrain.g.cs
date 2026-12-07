using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace KhaozEngine.Native.Interop;

internal partial struct khaoz_terrain_vec3
{
    public float x;

    public float y;

    public float z;
}

internal partial struct khaoz_terrain_biome_band
{
    public float start;

    public float end;

    public float base_height;

    public float hill_amplitude;

    [NativeTypeName("uint8_t")]
    public byte biome;

    [NativeTypeName("uint8_t[3]")]
    public _reserved_e__FixedBuffer reserved;

    [InlineArray(3)]
    public partial struct _reserved_e__FixedBuffer
    {
        public byte e0;
    }
}

internal partial struct khaoz_terrain_biome_weights
{
    [NativeTypeName("float[6]")]
    public _shares_e__FixedBuffer shares;

    [NativeTypeName("uint8_t")]
    public byte dominant;

    [NativeTypeName("uint8_t[3]")]
    public _reserved_e__FixedBuffer reserved;

    [InlineArray(6)]
    public partial struct _shares_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(3)]
    public partial struct _reserved_e__FixedBuffer
    {
        public byte e0;
    }
}

internal enum khaoz_terrain_field_channels
{
    KHAOZ_TERRAIN_HEIGHT = 1,
    KHAOZ_TERRAIN_NORMAL = 2,
    KHAOZ_TERRAIN_DOMINANT = 4,
    KHAOZ_TERRAIN_WEIGHTS = 8,
    KHAOZ_TERRAIN_WATER_LEVEL = 16,
}

internal partial struct khaoz_terrain_field_sample
{
    public float height;

    public float water_level;

    public khaoz_terrain_vec3 normal;

    public khaoz_terrain_biome_weights weights;
}

internal enum khaoz_terrain_ground_channels
{
    KHAOZ_TERRAIN_GROUND_HEIGHT = 1,
    KHAOZ_TERRAIN_GROUND_NORMAL = 2,
    KHAOZ_TERRAIN_GROUND_WALKABLE = 4,
}

internal partial struct khaoz_terrain_ground_sample
{
    public float height;

    public khaoz_terrain_vec3 normal;

    [NativeTypeName("uint8_t")]
    public byte walkable;

    [NativeTypeName("uint8_t[3]")]
    public _reserved_e__FixedBuffer reserved;

    [InlineArray(3)]
    public partial struct _reserved_e__FixedBuffer
    {
        public byte e0;
    }
}

internal partial struct khaoz_terrain_ray_desc
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;

    public khaoz_terrain_vec3 origin;

    public khaoz_terrain_vec3 direction;

    public float max_distance;

    public float step;

    [NativeTypeName("int32_t")]
    public int bisect_iterations;
}

internal partial struct khaoz_terrain_ray_hit
{
    public khaoz_terrain_vec3 position;

    [NativeTypeName("uint8_t")]
    public byte hit;

    [NativeTypeName("uint8_t[3]")]
    public _reserved_e__FixedBuffer reserved;

    [InlineArray(3)]
    public partial struct _reserved_e__FixedBuffer
    {
        public byte e0;
    }
}

internal enum khaoz_terrain_feature_kind
{
    KHAOZ_TERRAIN_LAKE = 0,
    KHAOZ_TERRAIN_RIDGE = 1,
    KHAOZ_TERRAIN_FLATTEN = 2,
    KHAOZ_TERRAIN_RIM = 3,
}

internal partial struct khaoz_terrain_lake
{
    public float center_x;

    public float center_z;

    public float radius;

    public float depth;

    public float inner_fraction;

    public float outer_fraction;
}

internal partial struct khaoz_terrain_ridge
{
    public float point_x;

    public float point_z;

    public float direction_x;

    public float direction_z;

    public float height;

    public float width;

    public float pass_along;

    public float pass_width;
}

internal partial struct khaoz_terrain_flatten
{
    public float center_x;

    public float center_z;

    public float radius;

    public float target_height;

    public float blend;
}

internal partial struct khaoz_terrain_rim
{
    public float center_x;

    public float center_z;

    public float inner_radius;

    public float outer_radius;

    public float wall_height;

    public float ruggedness;

    public float crest_frequency;

    [NativeTypeName("int32_t")]
    public int seed;

    [NativeTypeName("uint32_t")]
    public uint pass_offset;

    [NativeTypeName("uint32_t")]
    public uint pass_count;
}

[StructLayout(LayoutKind.Explicit)]
internal partial struct khaoz_terrain_feature_data
{
    [FieldOffset(0)]
    public khaoz_terrain_lake lake;

    [FieldOffset(0)]
    public khaoz_terrain_ridge ridge;

    [FieldOffset(0)]
    public khaoz_terrain_flatten flatten;

    [FieldOffset(0)]
    public khaoz_terrain_rim rim;
}

internal partial struct khaoz_terrain_feature
{
    [NativeTypeName("uint32_t")]
    public uint kind;

    public khaoz_terrain_feature_data data;
}

internal partial struct khaoz_terrain_rim_pass
{
    public float angle_radians;

    public float half_width;

    public float falloff;
}

internal unsafe partial struct khaoz_terrain_config_desc
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;

    [NativeTypeName("int32_t")]
    public int seed;

    [NativeTypeName("int32_t")]
    public int detail_octaves;

    public float water_level;

    public float biome_blend;

    public float gentle_frequency;

    public float gentle_amplitude;

    public float detail_frequency;

    [NativeTypeName("uint32_t")]
    public uint reserved0;

    [NativeTypeName("const khaoz_terrain_biome_band *")]
    public khaoz_terrain_biome_band* bands;

    [NativeTypeName("uint32_t")]
    public uint band_count;

    [NativeTypeName("uint32_t")]
    public uint reserved1;

    [NativeTypeName("const khaoz_terrain_feature *")]
    public khaoz_terrain_feature* features;

    [NativeTypeName("uint32_t")]
    public uint feature_count;

    [NativeTypeName("uint32_t")]
    public uint reserved2;

    [NativeTypeName("const khaoz_terrain_rim_pass *")]
    public khaoz_terrain_rim_pass* passes;

    [NativeTypeName("uint32_t")]
    public uint pass_count;

    [NativeTypeName("uint32_t")]
    public uint reserved3;
}

internal partial struct khaoz_terrain_tile_coord
{
    [NativeTypeName("int32_t")]
    public int tile_x;

    [NativeTypeName("int32_t")]
    public int tile_z;
}

internal partial struct khaoz_terrain_sculpt_tile
{
    [NativeTypeName("int32_t")]
    public int tile_x;

    [NativeTypeName("int32_t")]
    public int tile_z;

    [NativeTypeName("float[1024]")]
    public _deltas_e__FixedBuffer deltas;

    [InlineArray(1024)]
    public partial struct _deltas_e__FixedBuffer
    {
        public float e0;
    }
}

internal unsafe partial struct khaoz_terrain_sculpt_patch_desc
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;

    public float cell_size;

    [NativeTypeName("uint32_t")]
    public uint reserved0;

    [NativeTypeName("const khaoz_terrain_tile_coord *")]
    public khaoz_terrain_tile_coord* removals;

    [NativeTypeName("uint32_t")]
    public uint removal_count;

    [NativeTypeName("uint32_t")]
    public uint reserved1;

    [NativeTypeName("const khaoz_terrain_sculpt_tile *")]
    public khaoz_terrain_sculpt_tile* upserts;

    [NativeTypeName("uint32_t")]
    public uint upsert_count;

    [NativeTypeName("uint32_t")]
    public uint reserved2;
}

internal static unsafe partial class KhaozNative
{
    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_terrain_set_config([NativeTypeName("khaoz_worldstore_token")] ulong token, [NativeTypeName("const khaoz_terrain_config_desc *")] khaoz_terrain_config_desc* desc);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_terrain_patch_sculpt([NativeTypeName("khaoz_worldstore_token")] ulong token, [NativeTypeName("const khaoz_terrain_sculpt_patch_desc *")] khaoz_terrain_sculpt_patch_desc* desc);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_terrain_sample_field([NativeTypeName("khaoz_worldstore_token")] ulong token, float x, float z, [NativeTypeName("uint32_t")] uint channels, khaoz_terrain_field_sample* sample);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_terrain_ground([NativeTypeName("khaoz_worldstore_token")] ulong token, float x, float z, float max_slope_radians, [NativeTypeName("uint32_t")] uint channels, khaoz_terrain_ground_sample* sample);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_terrain_raycast([NativeTypeName("khaoz_worldstore_token")] ulong token, [NativeTypeName("const khaoz_terrain_ray_desc *")] khaoz_terrain_ray_desc* desc, khaoz_terrain_ray_hit* hit);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_terrain_apply_feature([NativeTypeName("const khaoz_terrain_feature *")] khaoz_terrain_feature* feature, [NativeTypeName("const khaoz_terrain_rim_pass *")] khaoz_terrain_rim_pass* passes, [NativeTypeName("uint32_t")] uint pass_count, float x, float z, float height, float* result);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float khaoz_terrain_sculpt_delta(float fx, float fz, float d00, float d10, float d01, float d11);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float khaoz_terrain_smooth_step(float a, float b, float x);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float khaoz_terrain_hash2([NativeTypeName("int32_t")] int gx, [NativeTypeName("int32_t")] int gz, [NativeTypeName("int32_t")] int seed);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float khaoz_terrain_value_noise(float x, float z, [NativeTypeName("int32_t")] int seed);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float khaoz_terrain_fbm(float x, float z, [NativeTypeName("int32_t")] int seed, [NativeTypeName("int32_t")] int octaves, float lacunarity, float gain);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float khaoz_terrain_turbulence(float x, float z, [NativeTypeName("int32_t")] int seed, [NativeTypeName("int32_t")] int octaves, float lacunarity, float gain);
}
