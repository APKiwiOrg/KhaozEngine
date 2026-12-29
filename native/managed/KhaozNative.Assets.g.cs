using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace KhaozEngine.Native.Interop;

internal enum khaoz_assets_kind
{
    KHAOZ_ASSETS_TEXTURE = 1,
    KHAOZ_ASSETS_MATERIAL = 2,
    KHAOZ_ASSETS_MESH = 3,
    KHAOZ_ASSETS_SAMPLING_RETIREMENT = 4,
    KHAOZ_ASSETS_GRADE_LOOK = 5,
    KHAOZ_ASSETS_SKINNED_MESH = 6,
    KHAOZ_ASSETS_WATER_OPTICS = 7,
    KHAOZ_ASSETS_WATER_BATHYMETRY = 8,
    KHAOZ_ASSETS_WATER_SPECTRUM = 9,
    KHAOZ_ASSETS_INTERIOR_FIELD = 10,
    KHAOZ_ASSETS_TEXTURE_ARRAY = 11,
    KHAOZ_ASSETS_GROUND_MATERIAL = 12,
    KHAOZ_ASSETS_FOLIAGE_BATCH = 13,
    KHAOZ_ASSETS_TRANSFER = 14,
}

internal enum khaoz_assets_field
{
    KHAOZ_ASSETS_WIDTH = 1,
    KHAOZ_ASSETS_HEIGHT = 2,
    KHAOZ_ASSETS_FORMAT = 3,
    KHAOZ_ASSETS_MIP_POLICY = 4,
    KHAOZ_ASSETS_PIXELS = 5,
    KHAOZ_ASSETS_PIXEL_BYTES = 6,
    KHAOZ_ASSETS_ALPHA_CUTOFF = 7,
    KHAOZ_ASSETS_VERTEX_STRIDE = 8,
    KHAOZ_ASSETS_VERTEX_COUNT = 9,
    KHAOZ_ASSETS_VERTICES = 10,
    KHAOZ_ASSETS_VERTEX_BYTES = 11,
    KHAOZ_ASSETS_OUTLINE_STRIDE = 12,
    KHAOZ_ASSETS_OUTLINE_NORMALS = 13,
    KHAOZ_ASSETS_OUTLINE_BYTES = 14,
    KHAOZ_ASSETS_INDEX_FORMAT = 15,
    KHAOZ_ASSETS_INDEX_COUNT = 16,
    KHAOZ_ASSETS_INDICES = 17,
    KHAOZ_ASSETS_INDEX_BYTES = 18,
    KHAOZ_ASSETS_CALLER_KEY = 19,
    KHAOZ_ASSETS_EMISSIVE_FACTOR = 20,
    KHAOZ_ASSETS_BONE_COUNT = 21,
    KHAOZ_ASSETS_SOURCE = 22,
    KHAOZ_ASSETS_BOUNDS = 23,
    KHAOZ_ASSETS_MODE = 24,
    KHAOZ_ASSETS_CASCADE_COUNT = 25,
    KHAOZ_ASSETS_LAYER_COUNT = 26,
    KHAOZ_ASSETS_LEVEL_COUNT = 27,
    KHAOZ_ASSETS_SUPPLIED_LEVELS = 28,
    KHAOZ_ASSETS_IMAGE_COUNT = 29,
    KHAOZ_ASSETS_PARAMS = 30,
    KHAOZ_ASSETS_PARAMS_BYTES = 31,
    KHAOZ_ASSETS_SAMPLER_FILTER = 32,
    KHAOZ_ASSETS_PROGRAM = 33,
    KHAOZ_ASSETS_INSTANCES = 34,
    KHAOZ_ASSETS_INSTANCE_COUNT = 35,
    KHAOZ_ASSETS_INSTANCE_BYTES = 36,
    KHAOZ_ASSETS_PATCHES = 37,
    KHAOZ_ASSETS_PATCH_COUNT = 38,
    KHAOZ_ASSETS_PATCH_BYTES = 39,
    KHAOZ_ASSETS_PATCH_MESH = 40,
    KHAOZ_ASSETS_PATCH_RANGE = 41,
    KHAOZ_ASSETS_PATCH_VALUE = 42,
    KHAOZ_ASSETS_PATCH_FLAGS = 43,
    KHAOZ_ASSETS_RESERVED = 44,
    KHAOZ_ASSETS_FAMILY = 45,
    KHAOZ_ASSETS_SURFACE = 46,
    KHAOZ_ASSETS_KIND = 47,
    KHAOZ_ASSETS_STREAM = 48,
    KHAOZ_ASSETS_OFFSET = 49,
    KHAOZ_ASSETS_BYTES = 50,
    KHAOZ_ASSETS_BYTE_COUNT = 51,
    KHAOZ_ASSETS_REFERENCE = 52,
    KHAOZ_ASSETS_WATER_DOMAIN_BYTES = 53,
    KHAOZ_ASSETS_FLAGS = 54,
    KHAOZ_ASSETS_ANCHOR = 55,
}

internal enum khaoz_assets_reason
{
    KHAOZ_ASSETS_REASON_INCOMPLETE = 57,
    KHAOZ_ASSETS_REASON_SUBMITTED = 58,
    KHAOZ_ASSETS_REASON_DESCRIPTOR_SIZE = 64,
    KHAOZ_ASSETS_REASON_DESCRIPTOR_VERSION = 65,
    KHAOZ_ASSETS_REASON_DESCRIPTOR_FIELD = 66,
    KHAOZ_ASSETS_REASON_STALE = 67,
    KHAOZ_ASSETS_REASON_KIND = 68,
    KHAOZ_ASSETS_REASON_IN_USE = 69,
    KHAOZ_ASSETS_REASON_PROGRAM_REQUIRED = 70,
    KHAOZ_ASSETS_REASON_PROGRAM_LAYOUT = 71,
    KHAOZ_ASSETS_REASON_GPU_FAILURE = 72,
    KHAOZ_ASSETS_REASON_HOST_ALLOCATION = 73,
    KHAOZ_ASSETS_REASON_DUPLICATE_KEY = 74,
}

internal unsafe partial struct khaoz_assets_texture_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint32_t")]
    public uint width;

    [NativeTypeName("uint32_t")]
    public uint height;

    [NativeTypeName("uint32_t")]
    public uint format;

    [NativeTypeName("uint32_t")]
    public uint level_count;

    [NativeTypeName("const void *")]
    public void* pixels;

    [NativeTypeName("uint32_t")]
    public uint pixel_bytes;

    [NativeTypeName("uint32_t")]
    public uint caller_key;
}

internal unsafe partial struct khaoz_assets_image
{
    [NativeTypeName("const void *")]
    public void* pixels;

    [NativeTypeName("uint32_t")]
    public uint pixel_bytes;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal unsafe partial struct khaoz_assets_texture_array_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint32_t")]
    public uint width;

    [NativeTypeName("uint32_t")]
    public uint height;

    [NativeTypeName("uint32_t")]
    public uint format;

    [NativeTypeName("uint32_t")]
    public uint layer_count;

    [NativeTypeName("uint32_t")]
    public uint level_count;

    [NativeTypeName("uint32_t")]
    public uint supplied_levels;

    [NativeTypeName("const khaoz_assets_image *")]
    public khaoz_assets_image* images;

    [NativeTypeName("uint32_t")]
    public uint image_count;
}

internal unsafe partial struct khaoz_assets_grade_look_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint64_t")]
    public ulong caller_key;

    [NativeTypeName("const void *")]
    public void* pixels;

    [NativeTypeName("uint32_t")]
    public uint pixel_bytes;
}

internal enum khaoz_assets_water_optics_mode
{
    KHAOZ_ASSETS_WATER_OPTICS_BILINEAR = 1,
    KHAOZ_ASSETS_WATER_OPTICS_TRIANGLES = 2,
}

internal unsafe partial struct khaoz_assets_water_optics_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint64_t")]
    public ulong caller_key;

    [NativeTypeName("const void *")]
    public void* pixels;

    [NativeTypeName("uint32_t")]
    public uint pixel_bytes;

    [NativeTypeName("uint32_t")]
    public uint width;

    [NativeTypeName("uint32_t")]
    public uint height;

    [NativeTypeName("uint32_t")]
    public uint mode;
}

internal unsafe partial struct khaoz_assets_water_bathymetry_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint64_t")]
    public ulong caller_key;

    [NativeTypeName("const void *")]
    public void* pixels;

    [NativeTypeName("uint32_t")]
    public uint pixel_bytes;

    [NativeTypeName("uint32_t")]
    public uint resolution;
}

internal unsafe partial struct khaoz_assets_water_spectrum_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint64_t")]
    public ulong caller_key;

    [NativeTypeName("const void *")]
    public void* pixels;

    [NativeTypeName("uint32_t")]
    public uint pixel_bytes;

    [NativeTypeName("uint32_t")]
    public uint resolution;

    [NativeTypeName("uint32_t")]
    public uint cascade_count;

    [NativeTypeName("float[3]")]
    public _tile_metres_e__FixedBuffer tile_metres;

    [NativeTypeName("float[3]")]
    public _slope_variance_e__FixedBuffer slope_variance;

    [NativeTypeName("float[3]")]
    public _mean_wave_number_e__FixedBuffer mean_wave_number;

    public float significant_height;

    [InlineArray(3)]
    public partial struct _tile_metres_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(3)]
    public partial struct _slope_variance_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(3)]
    public partial struct _mean_wave_number_e__FixedBuffer
    {
        public float e0;
    }
}

internal unsafe partial struct khaoz_assets_interior_field_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint64_t")]
    public ulong caller_key;

    [NativeTypeName("const void *")]
    public void* pixels;

    [NativeTypeName("uint32_t")]
    public uint pixel_bytes;

    [NativeTypeName("uint32_t")]
    public uint cells;
}

internal enum khaoz_assets_foliage_patch_flags
{
    KHAOZ_ASSETS_FOLIAGE_CASTS_SHADOWS = ((int)(1U << 0)),
    KHAOZ_ASSETS_FOLIAGE_CUSTOM_MOTION = ((int)(1U << 1)),
}

internal partial struct khaoz_assets_foliage_patch
{
    [NativeTypeName("uint64_t")]
    public ulong mesh_key;

    [NativeTypeName("uint32_t")]
    public uint first_instance;

    [NativeTypeName("uint32_t")]
    public uint instance_count;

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

    [NativeTypeName("uint32_t")]
    public uint flags;

    [NativeTypeName("uint32_t")]
    public uint reserved;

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

internal enum khaoz_assets_foliage_flags
{
    KHAOZ_ASSETS_FOLIAGE_ANCHORED = ((int)(1U << 0)),
}

internal unsafe partial struct khaoz_assets_foliage_batch_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint64_t")]
    public ulong caller_key;

    [NativeTypeName("const void *")]
    public void* instances;

    [NativeTypeName("const khaoz_assets_foliage_patch *")]
    public khaoz_assets_foliage_patch* patches;

    [NativeTypeName("uint32_t")]
    public uint instance_count;

    [NativeTypeName("uint32_t")]
    public uint instance_bytes;

    [NativeTypeName("uint32_t")]
    public uint patch_count;

    [NativeTypeName("uint32_t")]
    public uint patch_bytes;

    [NativeTypeName("uint32_t")]
    public uint flags;

    [NativeTypeName("uint32_t")]
    public uint reserved;

    [NativeTypeName("int64_t[3]")]
    public _anchor_e__FixedBuffer anchor;

    [InlineArray(3)]
    public partial struct _anchor_e__FixedBuffer
    {
        public long e0;
    }
}

internal partial struct khaoz_assets_material_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("khaoz_render_resource_token")]
    public ulong albedo;

    public float alpha_cutoff;

    [NativeTypeName("float[3]")]
    public _emissive_factor_e__FixedBuffer emissive_factor;

    [NativeTypeName("khaoz_render_resource_token")]
    public ulong normal;

    [NativeTypeName("khaoz_render_resource_token")]
    public ulong roughness;

    [NativeTypeName("khaoz_render_resource_token")]
    public ulong emissive;

    [InlineArray(3)]
    public partial struct _emissive_factor_e__FixedBuffer
    {
        public float e0;
    }
}

internal enum khaoz_assets_program
{
    KHAOZ_ASSETS_PROGRAM_MODEL = 0,
    KHAOZ_ASSETS_PROGRAM_GROUND_TILE = 1,
    KHAOZ_ASSETS_PROGRAM_GROUND_RELIEF = 2,
    KHAOZ_ASSETS_PROGRAM_GROUND_RELIEF_HEX = 3,
    KHAOZ_ASSETS_PROGRAM_GROUND_SPLAT = 4,
}

internal enum khaoz_assets_ground_family
{
    KHAOZ_ASSETS_FAMILY_TILE = 1,
    KHAOZ_ASSETS_FAMILY_RELIEF = 2,
    KHAOZ_ASSETS_FAMILY_SPLAT = 3,
}

internal unsafe partial struct khaoz_assets_ground_material_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint64_t")]
    public ulong caller_key;

    [NativeTypeName("uint32_t")]
    public uint family;

    [NativeTypeName("uint32_t")]
    public uint reserved;

    [NativeTypeName("khaoz_render_resource_token")]
    public ulong albedo;

    [NativeTypeName("khaoz_render_resource_token")]
    public ulong surface;

    [NativeTypeName("const void *")]
    public void* @params;

    [NativeTypeName("uint32_t")]
    public uint params_bytes;

    [NativeTypeName("uint32_t")]
    public uint sampler_filter;

    [NativeTypeName("uint32_t")]
    public uint max_anisotropy;

    [NativeTypeName("int32_t")]
    public int mip_lod_bias;
}

internal unsafe partial struct khaoz_assets_mesh_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("khaoz_render_resource_token")]
    public ulong material;

    [NativeTypeName("uint64_t")]
    public ulong caller_key;

    [NativeTypeName("uint32_t")]
    public uint vertex_count;

    [NativeTypeName("uint32_t")]
    public uint vertex_stride;

    [NativeTypeName("const void *")]
    public void* vertices;

    [NativeTypeName("uint32_t")]
    public uint vertex_bytes;

    [NativeTypeName("uint32_t")]
    public uint outline_stride;

    [NativeTypeName("const void *")]
    public void* outline_normals;

    [NativeTypeName("uint32_t")]
    public uint outline_bytes;

    [NativeTypeName("uint32_t")]
    public uint index_count;

    [NativeTypeName("const void *")]
    public void* indices;

    [NativeTypeName("uint32_t")]
    public uint index_bytes;

    [NativeTypeName("uint32_t")]
    public uint index_format;

    [NativeTypeName("uint32_t")]
    public uint program;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal unsafe partial struct khaoz_assets_skinned_mesh_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("khaoz_render_resource_token")]
    public ulong material;

    [NativeTypeName("khaoz_render_resource_token")]
    public ulong source;

    [NativeTypeName("uint64_t")]
    public ulong caller_key;

    [NativeTypeName("const void *")]
    public void* vertices;

    [NativeTypeName("uint32_t")]
    public uint vertex_count;

    [NativeTypeName("uint32_t")]
    public uint vertex_stride;

    [NativeTypeName("uint32_t")]
    public uint vertex_bytes;

    [NativeTypeName("uint32_t")]
    public uint bone_count;

    [NativeTypeName("const void *")]
    public void* indices;

    [NativeTypeName("uint32_t")]
    public uint index_count;

    [NativeTypeName("uint32_t")]
    public uint index_bytes;

    [NativeTypeName("uint32_t")]
    public uint index_format;

    [NativeTypeName("float[4]")]
    public _bounds_e__FixedBuffer bounds;

    [NativeTypeName("uint32_t")]
    public uint reserved;

    [InlineArray(4)]
    public partial struct _bounds_e__FixedBuffer
    {
        public float e0;
    }
}

internal enum khaoz_assets_stream
{
    KHAOZ_ASSETS_STREAM_VERTICES = 1,
    KHAOZ_ASSETS_STREAM_OUTLINE_NORMALS = 2,
    KHAOZ_ASSETS_STREAM_INDICES = 3,
    KHAOZ_ASSETS_STREAM_WATER_DOMAIN = 4,
    KHAOZ_ASSETS_STREAM_PARAMS = 5,
    KHAOZ_ASSETS_STREAM_TEXELS = 6,
    KHAOZ_ASSETS_STREAM_INSTANCES = 7,
}

internal unsafe partial struct khaoz_assets_staged_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint32_t")]
    public uint kind;

    [NativeTypeName("uint32_t")]
    public uint water_domain_bytes;

    [NativeTypeName("const khaoz_assets_texture_desc *")]
    public khaoz_assets_texture_desc* texture;

    [NativeTypeName("const khaoz_assets_material_desc *")]
    public khaoz_assets_material_desc* material;

    [NativeTypeName("const khaoz_assets_mesh_desc *")]
    public khaoz_assets_mesh_desc* mesh;

    [NativeTypeName("const khaoz_assets_texture_array_desc *")]
    public khaoz_assets_texture_array_desc* texture_array;

    [NativeTypeName("const khaoz_assets_ground_material_desc *")]
    public khaoz_assets_ground_material_desc* ground_material;

    [NativeTypeName("const khaoz_assets_foliage_batch_desc *")]
    public khaoz_assets_foliage_batch_desc* foliage_batch;
}

internal unsafe partial struct khaoz_assets_write_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint32_t")]
    public uint stream;

    [NativeTypeName("uint32_t")]
    public uint byte_count;

    [NativeTypeName("uint64_t")]
    public ulong offset;

    [NativeTypeName("const void *")]
    public void* bytes;
}

internal partial struct khaoz_assets_publish_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint64_t")]
    public ulong caller_key;

    [NativeTypeName("khaoz_render_resource_token[4]")]
    public _references_e__FixedBuffer references;

    [InlineArray(4)]
    public partial struct _references_e__FixedBuffer
    {
        public ulong e0;
    }
}

internal unsafe partial struct khaoz_assets_outline_part
{
    [NativeTypeName("const void *")]
    public void* vertices;

    [NativeTypeName("uint64_t")]
    public ulong vertex_bytes;

    [NativeTypeName("uint32_t")]
    public uint vertex_count;

    [NativeTypeName("uint32_t")]
    public uint vertex_stride;

    [NativeTypeName("const uint32_t *")]
    public uint* indices;

    [NativeTypeName("uint64_t")]
    public ulong index_bytes;

    [NativeTypeName("uint32_t")]
    public uint index_count;

    public float* normals;

    [NativeTypeName("uint64_t")]
    public ulong normal_bytes;
}

internal unsafe partial struct khaoz_assets_outline_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("const khaoz_assets_outline_part *")]
    public khaoz_assets_outline_part* parts;

    [NativeTypeName("uint32_t")]
    public uint part_count;
}

internal static unsafe partial class KhaozNative
{
    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_assets_texture_create([NativeTypeName("khaoz_renderer_token")] ulong renderer, [NativeTypeName("const khaoz_assets_texture_desc *")] khaoz_assets_texture_desc* desc, [NativeTypeName("khaoz_render_resource_token *")] ulong* texture, khaoz_render_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_assets_texture_unpublish([NativeTypeName("khaoz_renderer_token")] ulong renderer, [NativeTypeName("khaoz_render_resource_token")] ulong texture, khaoz_render_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_assets_material_create([NativeTypeName("khaoz_renderer_token")] ulong renderer, [NativeTypeName("const khaoz_assets_material_desc *")] khaoz_assets_material_desc* desc, [NativeTypeName("khaoz_render_resource_token *")] ulong* material, khaoz_render_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_assets_mesh_create([NativeTypeName("khaoz_renderer_token")] ulong renderer, [NativeTypeName("const khaoz_assets_mesh_desc *")] khaoz_assets_mesh_desc* desc, [NativeTypeName("khaoz_render_resource_token *")] ulong* mesh, khaoz_render_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_assets_skinned_mesh_create([NativeTypeName("khaoz_renderer_token")] ulong renderer, [NativeTypeName("const khaoz_assets_skinned_mesh_desc *")] khaoz_assets_skinned_mesh_desc* desc, [NativeTypeName("khaoz_render_resource_token *")] ulong* mesh, khaoz_render_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_assets_skinned_mesh_set_bounds([NativeTypeName("khaoz_renderer_token")] ulong renderer, [NativeTypeName("khaoz_render_resource_token")] ulong mesh, [NativeTypeName("const float[4]")] float* bounds, khaoz_render_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_assets_set_anisotropy([NativeTypeName("khaoz_renderer_token")] ulong renderer, [NativeTypeName("int32_t")] int requested, [NativeTypeName("khaoz_render_resource_token *")] ulong* retired, khaoz_render_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_assets_mesh_unpublish([NativeTypeName("khaoz_renderer_token")] ulong renderer, [NativeTypeName("khaoz_render_resource_token")] ulong mesh, khaoz_render_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_assets_mesh_attach_water_domain([NativeTypeName("khaoz_renderer_token")] ulong renderer, [NativeTypeName("khaoz_render_resource_token")] ulong mesh, [NativeTypeName("const void *")] void* domain, [NativeTypeName("uint32_t")] uint domain_bytes, khaoz_render_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_assets_grade_look_create([NativeTypeName("khaoz_renderer_token")] ulong renderer, [NativeTypeName("const khaoz_assets_grade_look_desc *")] khaoz_assets_grade_look_desc* desc, [NativeTypeName("khaoz_render_resource_token *")] ulong* look, khaoz_render_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_assets_grade_look_unpublish([NativeTypeName("khaoz_renderer_token")] ulong renderer, [NativeTypeName("khaoz_render_resource_token")] ulong look, khaoz_render_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_assets_grade_look_read_atlas([NativeTypeName("khaoz_renderer_token")] ulong renderer, [NativeTypeName("khaoz_render_resource_token")] ulong look, void* pixels, [NativeTypeName("uint32_t")] uint pixel_bytes, khaoz_render_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_assets_water_optics_create([NativeTypeName("khaoz_renderer_token")] ulong renderer, [NativeTypeName("const khaoz_assets_water_optics_desc *")] khaoz_assets_water_optics_desc* desc, [NativeTypeName("khaoz_render_resource_token *")] ulong* field, khaoz_render_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_assets_water_bathymetry_create([NativeTypeName("khaoz_renderer_token")] ulong renderer, [NativeTypeName("const khaoz_assets_water_bathymetry_desc *")] khaoz_assets_water_bathymetry_desc* desc, [NativeTypeName("khaoz_render_resource_token *")] ulong* field, khaoz_render_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_assets_water_spectrum_create([NativeTypeName("khaoz_renderer_token")] ulong renderer, [NativeTypeName("const khaoz_assets_water_spectrum_desc *")] khaoz_assets_water_spectrum_desc* desc, [NativeTypeName("khaoz_render_resource_token *")] ulong* field, khaoz_render_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_assets_water_field_unpublish([NativeTypeName("khaoz_renderer_token")] ulong renderer, [NativeTypeName("khaoz_render_resource_token")] ulong field, khaoz_render_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_assets_water_field_read([NativeTypeName("khaoz_renderer_token")] ulong renderer, [NativeTypeName("khaoz_render_resource_token")] ulong field, void* pixels, [NativeTypeName("uint32_t")] uint pixel_bytes, khaoz_render_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_assets_interior_field_create([NativeTypeName("khaoz_renderer_token")] ulong renderer, [NativeTypeName("const khaoz_assets_interior_field_desc *")] khaoz_assets_interior_field_desc* desc, [NativeTypeName("khaoz_render_resource_token *")] ulong* field, khaoz_render_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_assets_interior_field_unpublish([NativeTypeName("khaoz_renderer_token")] ulong renderer, [NativeTypeName("khaoz_render_resource_token")] ulong field, khaoz_render_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_assets_interior_field_read([NativeTypeName("khaoz_renderer_token")] ulong renderer, [NativeTypeName("khaoz_render_resource_token")] ulong field, void* pixels, [NativeTypeName("uint32_t")] uint pixel_bytes, khaoz_render_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_assets_texture_array_create([NativeTypeName("khaoz_renderer_token")] ulong renderer, [NativeTypeName("const khaoz_assets_texture_array_desc *")] khaoz_assets_texture_array_desc* desc, [NativeTypeName("khaoz_render_resource_token *")] ulong* array, khaoz_render_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_assets_ground_material_create([NativeTypeName("khaoz_renderer_token")] ulong renderer, [NativeTypeName("const khaoz_assets_ground_material_desc *")] khaoz_assets_ground_material_desc* desc, [NativeTypeName("khaoz_render_resource_token *")] ulong* material, khaoz_render_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_assets_ground_material_unpublish([NativeTypeName("khaoz_renderer_token")] ulong renderer, [NativeTypeName("khaoz_render_resource_token")] ulong material, khaoz_render_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_assets_ground_read([NativeTypeName("khaoz_renderer_token")] ulong renderer, [NativeTypeName("khaoz_render_resource_token")] ulong asset, void* bytes, [NativeTypeName("uint32_t")] uint byte_count, khaoz_render_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_assets_texture_array_read_level([NativeTypeName("khaoz_renderer_token")] ulong renderer, [NativeTypeName("khaoz_render_resource_token")] ulong array, [NativeTypeName("uint32_t")] uint level, [NativeTypeName("uint32_t")] uint layer, void* pixels, [NativeTypeName("uint32_t")] uint pixel_bytes, khaoz_render_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_assets_foliage_batch_create([NativeTypeName("khaoz_renderer_token")] ulong renderer, [NativeTypeName("const khaoz_assets_foliage_batch_desc *")] khaoz_assets_foliage_batch_desc* desc, [NativeTypeName("khaoz_render_resource_token *")] ulong* batch, khaoz_render_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_assets_foliage_batch_unpublish([NativeTypeName("khaoz_renderer_token")] ulong renderer, [NativeTypeName("khaoz_render_resource_token")] ulong batch, khaoz_render_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_assets_staged_begin([NativeTypeName("khaoz_renderer_token")] ulong renderer, [NativeTypeName("const khaoz_assets_staged_desc *")] khaoz_assets_staged_desc* desc, [NativeTypeName("khaoz_render_resource_token *")] ulong* asset, khaoz_render_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_assets_staged_write([NativeTypeName("khaoz_renderer_token")] ulong renderer, [NativeTypeName("khaoz_render_resource_token")] ulong asset, [NativeTypeName("const khaoz_assets_write_desc *")] khaoz_assets_write_desc* range, khaoz_render_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_assets_staged_submit([NativeTypeName("khaoz_renderer_token")] ulong renderer, [NativeTypeName("khaoz_render_resource_token")] ulong transfer, [NativeTypeName("const khaoz_render_resource_token *")] ulong* textures, [NativeTypeName("uint32_t")] uint texture_count, khaoz_render_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_assets_staged_ready([NativeTypeName("khaoz_renderer_token")] ulong renderer, [NativeTypeName("khaoz_render_resource_token")] ulong transfer, [NativeTypeName("uint32_t *")] uint* ready, khaoz_render_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_assets_staged_publish([NativeTypeName("khaoz_renderer_token")] ulong renderer, [NativeTypeName("khaoz_render_resource_token")] ulong asset, [NativeTypeName("const khaoz_assets_publish_desc *")] khaoz_assets_publish_desc* desc, khaoz_render_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_assets_stream_read([NativeTypeName("khaoz_renderer_token")] ulong renderer, [NativeTypeName("khaoz_render_resource_token")] ulong asset, [NativeTypeName("uint32_t")] uint stream, void* bytes, [NativeTypeName("uint32_t")] uint byte_count, khaoz_render_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_assets_release([NativeTypeName("khaoz_renderer_token")] ulong renderer, [NativeTypeName("khaoz_render_resource_token")] ulong resource, khaoz_render_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_assets_outline_normals([NativeTypeName("const khaoz_assets_outline_desc *")] khaoz_assets_outline_desc* desc);

    [NativeTypeName("#define KHAOZ_ASSETS_DESCRIPTOR_VERSION 1u")]
    public const uint KHAOZ_ASSETS_DESCRIPTOR_VERSION = 1U;

    [NativeTypeName("#define KHAOZ_ASSETS_GRADE_ATLAS_WIDTH 256u")]
    public const uint KHAOZ_ASSETS_GRADE_ATLAS_WIDTH = 256U;

    [NativeTypeName("#define KHAOZ_ASSETS_GRADE_ATLAS_HEIGHT 128u")]
    public const uint KHAOZ_ASSETS_GRADE_ATLAS_HEIGHT = 128U;

    [NativeTypeName("#define KHAOZ_ASSETS_GRADE_ATLAS_BYTES 262144u")]
    public const uint KHAOZ_ASSETS_GRADE_ATLAS_BYTES = 262144U;

    [NativeTypeName("#define KHAOZ_ASSETS_WATER_FIELD_MAX_SIDE 1024u")]
    public const uint KHAOZ_ASSETS_WATER_FIELD_MAX_SIDE = 1024U;

    [NativeTypeName("#define KHAOZ_ASSETS_WATER_SPECTRUM_MIN_SIDE 32u")]
    public const uint KHAOZ_ASSETS_WATER_SPECTRUM_MIN_SIDE = 32U;

    [NativeTypeName("#define KHAOZ_ASSETS_WATER_SPECTRUM_MAX_SIDE 256u")]
    public const uint KHAOZ_ASSETS_WATER_SPECTRUM_MAX_SIDE = 256U;

    [NativeTypeName("#define KHAOZ_ASSETS_WATER_SPECTRUM_MAX_CASCADES 3u")]
    public const uint KHAOZ_ASSETS_WATER_SPECTRUM_MAX_CASCADES = 3U;

    [NativeTypeName("#define KHAOZ_ASSETS_WATER_DOMAIN_VERSION 1u")]
    public const uint KHAOZ_ASSETS_WATER_DOMAIN_VERSION = 1U;

    [NativeTypeName("#define KHAOZ_ASSETS_WATER_DOMAIN_MAX_BYTES 16777216u")]
    public const uint KHAOZ_ASSETS_WATER_DOMAIN_MAX_BYTES = 16777216U;

    [NativeTypeName("#define KHAOZ_ASSETS_INTERIOR_FIELD_MAX_SIDE 4096u")]
    public const uint KHAOZ_ASSETS_INTERIOR_FIELD_MAX_SIDE = 4096U;

    [NativeTypeName("#define KHAOZ_ASSETS_GROUND_MAX_LAYERS 64u")]
    public const uint KHAOZ_ASSETS_GROUND_MAX_LAYERS = 64U;

    [NativeTypeName("#define KHAOZ_ASSETS_GROUND_TILE_PARAMS_BYTES 2080u")]
    public const uint KHAOZ_ASSETS_GROUND_TILE_PARAMS_BYTES = 2080U;

    [NativeTypeName("#define KHAOZ_ASSETS_GROUND_RELIEF_PARAMS_BYTES 4144u")]
    public const uint KHAOZ_ASSETS_GROUND_RELIEF_PARAMS_BYTES = 4144U;

    [NativeTypeName("#define KHAOZ_ASSETS_GROUND_SPLAT_LAYERS 5u")]
    public const uint KHAOZ_ASSETS_GROUND_SPLAT_LAYERS = 5U;

    [NativeTypeName("#define KHAOZ_ASSETS_GROUND_SPLAT_PARAMS_BYTES 112u")]
    public const uint KHAOZ_ASSETS_GROUND_SPLAT_PARAMS_BYTES = 112U;

    [NativeTypeName("#define KHAOZ_ASSETS_FOLIAGE_INSTANCE_BYTES 96u")]
    public const uint KHAOZ_ASSETS_FOLIAGE_INSTANCE_BYTES = 96U;
}
