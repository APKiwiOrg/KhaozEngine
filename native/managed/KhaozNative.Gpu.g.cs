using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace KhaozEngine.Native.Interop;

internal enum khaoz_gpu_reason
{
    KHAOZ_GPU_REASON_NONE = 0,
    KHAOZ_GPU_REASON_DESCRIPTOR = 1,
    KHAOZ_GPU_REASON_STALE = 2,
    KHAOZ_GPU_REASON_KIND = 3,
    KHAOZ_GPU_REASON_OWNER = 4,
    KHAOZ_GPU_REASON_LOADER = 5,
    KHAOZ_GPU_REASON_NO_DRIVER = 6,
    KHAOZ_GPU_REASON_ADAPTER = 7,
    KHAOZ_GPU_REASON_UNSUPPORTED = 8,
    KHAOZ_GPU_REASON_RECORDING = 9,
    KHAOZ_GPU_REASON_NOT_RECORDING = 10,
    KHAOZ_GPU_REASON_NOT_SEALED = 11,
    KHAOZ_GPU_REASON_ALREADY_SEALED = 12,
    KHAOZ_GPU_REASON_FENCE_BUSY = 13,
    KHAOZ_GPU_REASON_RANGE = 14,
    KHAOZ_GPU_REASON_ALIGNMENT = 15,
    KHAOZ_GPU_REASON_OVERLAP = 16,
    KHAOZ_GPU_REASON_STAGING = 17,
    KHAOZ_GPU_REASON_USED_WHILE_MAPPED = 18,
    KHAOZ_GPU_REASON_NOT_MAPPED = 19,
    KHAOZ_GPU_REASON_DEVICE_LOST = 20,
    KHAOZ_GPU_REASON_DRIVER = 21,
    KHAOZ_GPU_REASON_VALIDATION = 22,
    KHAOZ_GPU_REASON_INVALID_ARGUMENT = 23,
    KHAOZ_GPU_REASON_NO_DEVICES = 24,
    KHAOZ_GPU_REASON_LOADER_ENTRY_POINT = 25,
    KHAOZ_GPU_REASON_LOADER_VERSION = 26,
    KHAOZ_GPU_REASON_TEXTURE_BUSY = 27,
    KHAOZ_GPU_REASON_ALREADY_MAPPED = 28,
    KHAOZ_GPU_REASON_UPLOAD_DATA = 29,
    KHAOZ_GPU_REASON_SAMPLER_ADDRESS = 30,
    KHAOZ_GPU_REASON_SAMPLER_FILTER = 31,
    KHAOZ_GPU_REASON_FLOAT_CONTROLS = 32,
    KHAOZ_GPU_REASON_SPIRV_LENGTH = 33,
    KHAOZ_GPU_REASON_SHADER_MODULE = 34,
    KHAOZ_GPU_REASON_DESCRIPTOR_LAYOUT = 35,
    KHAOZ_GPU_REASON_DESCRIPTOR_POOL = 36,
    KHAOZ_GPU_REASON_DESCRIPTOR_ALLOCATE = 37,
    KHAOZ_GPU_REASON_LAYOUT_DYNAMIC = 38,
    KHAOZ_GPU_REASON_SET_COUNT = 39,
    KHAOZ_GPU_REASON_SET_BUFFER_WINDOW = 40,
    KHAOZ_GPU_REASON_SET_BUFFER_USAGE = 41,
    KHAOZ_GPU_REASON_SET_BUFFER_ALIGNMENT = 42,
    KHAOZ_GPU_REASON_SET_BUFFER_LIMIT = 43,
    KHAOZ_GPU_REASON_SET_TEXTURE_USAGE = 44,
}

internal enum khaoz_gpu_kind
{
    KHAOZ_GPU_KIND_DEVICE = 1,
    KHAOZ_GPU_KIND_BUFFER = 2,
    KHAOZ_GPU_KIND_COMMANDS = 3,
    KHAOZ_GPU_KIND_FENCE = 4,
    KHAOZ_GPU_KIND_TEXTURE = 5,
    KHAOZ_GPU_KIND_SAMPLER = 6,
    KHAOZ_GPU_KIND_SHADER_PROGRAM = 7,
    KHAOZ_GPU_KIND_RESOURCE_LAYOUT = 8,
    KHAOZ_GPU_KIND_RESOURCE_SET = 9,
}

internal enum khaoz_gpu_buffer_usage
{
    KHAOZ_GPU_BUFFER_VERTEX = 1,
    KHAOZ_GPU_BUFFER_INDEX = 2,
    KHAOZ_GPU_BUFFER_UNIFORM = 4,
    KHAOZ_GPU_BUFFER_STRUCTURED_READ = 8,
    KHAOZ_GPU_BUFFER_STRUCTURED_WRITE = 16,
    KHAOZ_GPU_BUFFER_INDIRECT = 32,
    KHAOZ_GPU_BUFFER_DYNAMIC = 64,
    KHAOZ_GPU_BUFFER_STAGING = 128,
}

internal enum khaoz_gpu_map_mode
{
    KHAOZ_GPU_MAP_READ = 0,
    KHAOZ_GPU_MAP_WRITE = 1,
    KHAOZ_GPU_MAP_READ_WRITE = 2,
}

internal partial struct khaoz_gpu_refusal
{
    [NativeTypeName("uint32_t")]
    public uint reason;

    [NativeTypeName("int32_t")]
    public int driver_result;

    [NativeTypeName("khaoz_gpu_handle")]
    public ulong subject;

    [NativeTypeName("khaoz_gpu_handle")]
    public ulong expected_owner;

    [NativeTypeName("khaoz_gpu_handle")]
    public ulong actual_owner;

    [NativeTypeName("uint32_t")]
    public uint expected_kind;

    [NativeTypeName("uint32_t")]
    public uint actual_kind;

    [NativeTypeName("uint32_t")]
    public uint existing_map_mode;

    [NativeTypeName("uint32_t")]
    public uint requested_map_mode;

    [NativeTypeName("uint32_t")]
    public uint invalid_value;

    [NativeTypeName("uint32_t")]
    public uint shader_stage;

    [NativeTypeName("uint32_t")]
    public uint binding;

    [NativeTypeName("uint32_t")]
    public uint required_usage;

    [NativeTypeName("uint64_t")]
    public ulong limit;
}

internal enum khaoz_gpu_validation_mode
{
    KHAOZ_GPU_VALIDATION_OFF = 0,
    KHAOZ_GPU_VALIDATION_ON = 1,
    KHAOZ_GPU_VALIDATION_STRICT = 2,
    KHAOZ_GPU_VALIDATION_SYNC = 3,
}

internal enum khaoz_gpu_adapter_class
{
    KHAOZ_GPU_ADAPTER_OTHER = 0,
    KHAOZ_GPU_ADAPTER_INTEGRATED = 1,
    KHAOZ_GPU_ADAPTER_DISCRETE = 2,
    KHAOZ_GPU_ADAPTER_VIRTUAL = 3,
    KHAOZ_GPU_ADAPTER_CPU = 4,
}

internal unsafe partial struct khaoz_gpu_adapter
{
    [NativeTypeName("const char *")]
    public sbyte* name;

    [NativeTypeName("const char *")]
    public sbyte* rejection;

    [NativeTypeName("uint8_t[16]")]
    public _persistent_id_e__FixedBuffer persistent_id;

    [NativeTypeName("uint32_t")]
    public uint adapter_class;

    [NativeTypeName("uint32_t")]
    public uint software_adapter;

    [InlineArray(16)]
    public partial struct _persistent_id_e__FixedBuffer
    {
        public byte e0;
    }
}

internal unsafe partial struct khaoz_gpu_device_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint32_t")]
    public uint validation;

    [NativeTypeName("const char *")]
    public sbyte* adapter_name;

    [NativeTypeName("khaoz_gpu_select_adapter")]
    public delegate* unmanaged[Cdecl]<khaoz_gpu_adapter*, uint, void*, int> select_adapter;

    public void* selection_context;

    [NativeTypeName("khaoz_gpu_validation_sink")]
    public delegate* unmanaged[Cdecl]<void*, uint, int, sbyte*, sbyte*, void> validation_sink;

    public void* validation_context;
}

internal partial struct khaoz_gpu_device_info
{
    [NativeTypeName("char[256]")]
    public _adapter_name_e__FixedBuffer adapter_name;

    [NativeTypeName("uint32_t")]
    public uint validation_armed;

    [NativeTypeName("uint32_t")]
    public uint validation_errors;

    [NativeTypeName("uint32_t")]
    public uint software_adapter;

    [NativeTypeName("uint32_t")]
    public uint device_lost;

    [NativeTypeName("uint32_t")]
    public uint sampler_anisotropy;

    [NativeTypeName("uint32_t")]
    public uint sampler_lod_bias;

    [NativeTypeName("uint32_t")]
    public uint shader_float_controls;

    [InlineArray(256)]
    public partial struct _adapter_name_e__FixedBuffer
    {
        public sbyte e0;
    }
}

internal partial struct khaoz_gpu_buffer_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint32_t")]
    public uint size_bytes;

    [NativeTypeName("uint32_t")]
    public uint usage;
}

internal enum khaoz_gpu_pixel_format
{
    KHAOZ_GPU_FORMAT_RGBA8_UNORM = 0,
    KHAOZ_GPU_FORMAT_R32_FLOAT = 1,
    KHAOZ_GPU_FORMAT_D32_FLOAT_S8_UINT = 2,
    KHAOZ_GPU_FORMAT_D24_UNORM_S8_UINT = 3,
    KHAOZ_GPU_FORMAT_R8_UNORM = 4,
    KHAOZ_GPU_FORMAT_BGRA8_UNORM = 5,
    KHAOZ_GPU_FORMAT_RGBA16_FLOAT = 6,
    KHAOZ_GPU_FORMAT_RG16_FLOAT = 7,
    KHAOZ_GPU_FORMAT_RGBA32_FLOAT = 8,
}

internal enum khaoz_gpu_texture_usage
{
    KHAOZ_GPU_TEXTURE_SAMPLED = 1,
    KHAOZ_GPU_TEXTURE_RENDER_TARGET = 2,
    KHAOZ_GPU_TEXTURE_DEPTH_STENCIL = 4,
    KHAOZ_GPU_TEXTURE_STAGING = 8,
    KHAOZ_GPU_TEXTURE_CUBEMAP = 16,
    KHAOZ_GPU_TEXTURE_GENERATE_MIPMAPS = 32,
    KHAOZ_GPU_TEXTURE_STORAGE = 64,
}

internal enum khaoz_gpu_sampler_filter
{
    KHAOZ_GPU_FILTER_POINT = 0,
    KHAOZ_GPU_FILTER_LINEAR = 1,
    KHAOZ_GPU_FILTER_ANISOTROPIC = 2,
}

internal enum khaoz_gpu_sampler_address
{
    KHAOZ_GPU_ADDRESS_WRAP = 0,
    KHAOZ_GPU_ADDRESS_MIRROR = 1,
    KHAOZ_GPU_ADDRESS_CLAMP = 2,
    KHAOZ_GPU_ADDRESS_BORDER = 3,
}

internal partial struct khaoz_gpu_texture_desc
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
    public uint mip_levels;

    [NativeTypeName("uint32_t")]
    public uint array_layers;

    [NativeTypeName("uint32_t")]
    public uint format;

    [NativeTypeName("uint32_t")]
    public uint usage;

    [NativeTypeName("uint32_t")]
    public uint sample_count;

    [NativeTypeName("uint32_t")]
    public uint is_array;
}

internal partial struct khaoz_gpu_texture_region
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint32_t")]
    public uint mip_level;

    [NativeTypeName("uint32_t")]
    public uint array_layer;

    [NativeTypeName("uint32_t")]
    public uint x;

    [NativeTypeName("uint32_t")]
    public uint y;

    [NativeTypeName("uint32_t")]
    public uint width;

    [NativeTypeName("uint32_t")]
    public uint height;
}

internal partial struct khaoz_gpu_texture_copy_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint32_t")]
    public uint source_mip;

    [NativeTypeName("uint32_t")]
    public uint source_layer;

    [NativeTypeName("uint32_t")]
    public uint target_mip;

    [NativeTypeName("uint32_t")]
    public uint target_layer;

    [NativeTypeName("uint32_t")]
    public uint width;

    [NativeTypeName("uint32_t")]
    public uint height;
}

internal unsafe partial struct khaoz_gpu_texture_mapping
{
    public void* data;

    [NativeTypeName("uint32_t")]
    public uint row_pitch;

    [NativeTypeName("uint32_t")]
    public uint size_bytes;
}

internal partial struct khaoz_gpu_sampler_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint32_t")]
    public uint filter;

    [NativeTypeName("uint32_t")]
    public uint address_u;

    [NativeTypeName("uint32_t")]
    public uint address_v;

    [NativeTypeName("uint32_t")]
    public uint address_w;

    [NativeTypeName("uint32_t")]
    public uint max_anisotropy;

    [NativeTypeName("int32_t")]
    public int mip_lod_bias;
}

internal enum khaoz_gpu_resource_kind
{
    KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER = 0,
    KHAOZ_GPU_RESOURCE_STRUCTURED_BUFFER_READ_ONLY = 1,
    KHAOZ_GPU_RESOURCE_STRUCTURED_BUFFER_READ_WRITE = 2,
    KHAOZ_GPU_RESOURCE_TEXTURE_READ_ONLY = 3,
    KHAOZ_GPU_RESOURCE_TEXTURE_READ_WRITE = 4,
    KHAOZ_GPU_RESOURCE_SAMPLER = 5,
}

internal enum khaoz_gpu_shader_stage
{
    KHAOZ_GPU_SHADER_VERTEX = 1,
    KHAOZ_GPU_SHADER_GEOMETRY = 2,
    KHAOZ_GPU_SHADER_TESSELLATION_CONTROL = 4,
    KHAOZ_GPU_SHADER_TESSELLATION_EVALUATION = 8,
    KHAOZ_GPU_SHADER_FRAGMENT = 16,
    KHAOZ_GPU_SHADER_COMPUTE = 32,
}

internal unsafe partial struct khaoz_gpu_shader_stage_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("const void *")]
    public void* spirv;

    [NativeTypeName("const char *")]
    public sbyte* entry_point;

    [NativeTypeName("uint32_t")]
    public uint spirv_bytes;

    [NativeTypeName("uint32_t")]
    public uint entry_point_bytes;

    [NativeTypeName("uint32_t")]
    public uint precise;
}

internal partial struct khaoz_gpu_shader_binding
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint32_t")]
    public uint set;

    [NativeTypeName("uint32_t")]
    public uint binding;

    [NativeTypeName("uint32_t")]
    public uint kind;
}

internal unsafe partial struct khaoz_gpu_shader_program_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("const khaoz_gpu_shader_stage_desc *")]
    public khaoz_gpu_shader_stage_desc* vertex;

    [NativeTypeName("const khaoz_gpu_shader_stage_desc *")]
    public khaoz_gpu_shader_stage_desc* fragment;

    [NativeTypeName("const khaoz_gpu_shader_binding *")]
    public khaoz_gpu_shader_binding* bindings;

    [NativeTypeName("uint32_t")]
    public uint binding_count;
}

internal partial struct khaoz_gpu_resource_layout_element
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint32_t")]
    public uint kind;

    [NativeTypeName("uint32_t")]
    public uint stages;

    [NativeTypeName("uint32_t")]
    public uint dynamic_offset;
}

internal unsafe partial struct khaoz_gpu_resource_layout_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("const khaoz_gpu_resource_layout_element *")]
    public khaoz_gpu_resource_layout_element* elements;

    [NativeTypeName("uint32_t")]
    public uint element_count;
}

internal partial struct khaoz_gpu_resource_binding
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("khaoz_gpu_handle")]
    public ulong resource;

    [NativeTypeName("uint32_t")]
    public uint offset;

    [NativeTypeName("uint32_t")]
    public uint range_bytes;
}

internal unsafe partial struct khaoz_gpu_resource_set_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("khaoz_gpu_handle")]
    public ulong layout;

    [NativeTypeName("const khaoz_gpu_resource_binding *")]
    public khaoz_gpu_resource_binding* bindings;

    [NativeTypeName("uint32_t")]
    public uint binding_count;
}

internal static unsafe partial class KhaozNative
{
    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_device_create([NativeTypeName("const khaoz_gpu_device_desc *")] khaoz_gpu_device_desc* desc, [NativeTypeName("khaoz_gpu_handle *")] ulong* device, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_device_describe([NativeTypeName("khaoz_gpu_handle")] ulong device, khaoz_gpu_device_info* info, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_device_wait([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("uint64_t")] ulong timeout_ns, [NativeTypeName("uint32_t *")] uint* completed, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_device_destroy([NativeTypeName("khaoz_gpu_handle")] ulong device, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_buffer_create([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("const khaoz_gpu_buffer_desc *")] khaoz_gpu_buffer_desc* desc, [NativeTypeName("khaoz_gpu_handle *")] ulong* buffer, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_commands_create([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle *")] ulong* commands, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_fence_create([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle *")] ulong* fence, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_resource_destroy([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong resource, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_commands_begin([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong commands, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_commands_end([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong commands, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_commands_update_buffer([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong commands, [NativeTypeName("khaoz_gpu_handle")] ulong buffer, [NativeTypeName("uint32_t")] uint offset, [NativeTypeName("const void *")] void* data, [NativeTypeName("uint32_t")] uint length, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_commands_copy_buffer([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong commands, [NativeTypeName("khaoz_gpu_handle")] ulong source, [NativeTypeName("uint32_t")] uint source_offset, [NativeTypeName("khaoz_gpu_handle")] ulong target, [NativeTypeName("uint32_t")] uint target_offset, [NativeTypeName("uint32_t")] uint length, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_submit([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong commands, [NativeTypeName("const khaoz_gpu_handle *")] ulong* fences, [NativeTypeName("uint32_t")] uint fence_count, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_fence_signaled([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong fence, [NativeTypeName("uint32_t *")] uint* signaled, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_fence_reset([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong fence, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_buffer_update([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong buffer, [NativeTypeName("uint32_t")] uint offset, [NativeTypeName("const void *")] void* data, [NativeTypeName("uint32_t")] uint length, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_buffer_map([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong buffer, [NativeTypeName("uint32_t")] uint mode, void** data, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_buffer_unmap([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong buffer, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_buffer_try_read([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong buffer, [NativeTypeName("khaoz_gpu_handle")] ulong fence, [NativeTypeName("uint32_t")] uint offset, void* data, [NativeTypeName("uint32_t")] uint length, [NativeTypeName("uint32_t *")] uint* completed, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_texture_create([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("const khaoz_gpu_texture_desc *")] khaoz_gpu_texture_desc* desc, [NativeTypeName("khaoz_gpu_handle *")] ulong* texture, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_texture_update([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong texture, [NativeTypeName("const khaoz_gpu_texture_region *")] khaoz_gpu_texture_region* region, [NativeTypeName("const void *")] void* data, [NativeTypeName("uint32_t")] uint length, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_commands_copy_texture([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong commands, [NativeTypeName("khaoz_gpu_handle")] ulong source, [NativeTypeName("khaoz_gpu_handle")] ulong target, [NativeTypeName("const khaoz_gpu_texture_copy_desc *")] khaoz_gpu_texture_copy_desc* region, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_texture_try_map([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong texture, [NativeTypeName("khaoz_gpu_handle")] ulong fence, [NativeTypeName("uint32_t")] uint mode, khaoz_gpu_texture_mapping* mapping, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_texture_unmap([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong texture, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_sampler_create([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("const khaoz_gpu_sampler_desc *")] khaoz_gpu_sampler_desc* desc, [NativeTypeName("khaoz_gpu_handle *")] ulong* sampler, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_shader_program_create([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("const khaoz_gpu_shader_program_desc *")] khaoz_gpu_shader_program_desc* desc, [NativeTypeName("khaoz_gpu_handle *")] ulong* program, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_resource_layout_create([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("const khaoz_gpu_resource_layout_desc *")] khaoz_gpu_resource_layout_desc* desc, [NativeTypeName("khaoz_gpu_handle *")] ulong* layout, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_resource_set_create([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("const khaoz_gpu_resource_set_desc *")] khaoz_gpu_resource_set_desc* desc, [NativeTypeName("khaoz_gpu_handle *")] ulong* set, khaoz_gpu_refusal* refusal);

    [NativeTypeName("#define KHAOZ_GPU_DESCRIPTOR_VERSION 2u")]
    public const uint KHAOZ_GPU_DESCRIPTOR_VERSION = 2U;
}
