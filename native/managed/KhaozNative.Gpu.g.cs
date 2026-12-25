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
    KHAOZ_GPU_REASON_PIPELINE_LAYOUT = 45,
    KHAOZ_GPU_REASON_GRAPHICS_PIPELINE = 46,
    KHAOZ_GPU_REASON_PIPELINE_DYNAMIC_LIMIT = 47,
    KHAOZ_GPU_REASON_PIPELINE_ENUM = 48,
    KHAOZ_GPU_REASON_PIPELINE_FEATURE = 49,
    KHAOZ_GPU_REASON_PIPELINE_BINDINGS = 50,
    KHAOZ_GPU_REASON_PIPELINE_DESCRIPTOR_LIMIT = 51,
    KHAOZ_GPU_REASON_PIPELINE_COLOR_BLEND = 52,
    KHAOZ_GPU_REASON_FRAMEBUFFER_EMPTY = 53,
    KHAOZ_GPU_REASON_FRAMEBUFFER_SHAPE = 54,
    KHAOZ_GPU_REASON_FRAMEBUFFER_VIEW = 55,
    KHAOZ_GPU_REASON_FRAMEBUFFER_NOT_BOUND = 56,
    KHAOZ_GPU_REASON_DEPTH_ATTACHMENT_MISSING = 57,
    KHAOZ_GPU_REASON_COLOR_ATTACHMENT_INDEX = 58,
    KHAOZ_GPU_REASON_FRAMEBUFFER_COLOR_COUNT = 59,
    KHAOZ_GPU_REASON_FRAMEBUFFER_DUPLICATE_ATTACHMENT = 60,
    KHAOZ_GPU_REASON_FRAMEBUFFER_EXTENT = 61,
    KHAOZ_GPU_REASON_GRAPHICS_PIPELINE_NOT_BOUND = 62,
    KHAOZ_GPU_REASON_PIPELINE_FRAMEBUFFER = 63,
    KHAOZ_GPU_REASON_DRAW_SET_INCOMPATIBLE = 64,
    KHAOZ_GPU_REASON_DRAW_SET_SLOT = 65,
    KHAOZ_GPU_REASON_SCISSOR_INDEX = 66,
    KHAOZ_GPU_REASON_SCISSOR_COORDINATE = 67,
    KHAOZ_GPU_REASON_DRAW_DYNAMIC_ELEMENT = 68,
    KHAOZ_GPU_REASON_DRAW_DYNAMIC_ALIGNMENT = 69,
    KHAOZ_GPU_REASON_DRAW_DYNAMIC_RANGE = 70,
    KHAOZ_GPU_REASON_DRAW_SET_MISSING = 71,
    KHAOZ_GPU_REASON_DRAW_ATTACHMENT_SAMPLED = 72,
    KHAOZ_GPU_REASON_DRAW_VERTEX_NOT_BOUND = 73,
    KHAOZ_GPU_REASON_DRAW_INDEX_NOT_BOUND = 74,
    KHAOZ_GPU_REASON_VERTEX_SLOT = 75,
    KHAOZ_GPU_REASON_GEOMETRY_BUFFER_USAGE = 76,
    KHAOZ_GPU_REASON_GEOMETRY_OFFSET = 77,
    KHAOZ_GPU_REASON_INDEX_FORMAT = 78,
    KHAOZ_GPU_REASON_DRAW_INDEX_RANGE = 79,
    KHAOZ_GPU_REASON_VERTEX_INPUT_MISSING = 80,
    KHAOZ_GPU_REASON_VERTEX_INPUT_TYPE = 81,
    KHAOZ_GPU_REASON_VERTEX_FETCH_RANGE = 82,
    KHAOZ_GPU_REASON_VERTEX_ATTRIBUTE_ALIGNMENT = 83,
    KHAOZ_GPU_REASON_VERTEX_STRIDE_ALIGNMENT = 84,
    KHAOZ_GPU_REASON_VERTEX_SPEC_CONSTANT_UNSUPPORTED = 85,
    KHAOZ_GPU_REASON_MIP_CHAIN_REQUIRED = 86,
    KHAOZ_GPU_REASON_VALIDATION_REENTRY = 87,
    KHAOZ_GPU_REASON_DEVICE_STATE = 88,
    KHAOZ_GPU_REASON_LOADER_VERSION_EXPORT = 89,
    KHAOZ_GPU_REASON_SHADER_STAGE = 90,
    KHAOZ_GPU_REASON_SHADER_PAYLOAD = 91,
    KHAOZ_GPU_REASON_SHADER_ENTRY_POINT = 92,
    KHAOZ_GPU_REASON_SHADER_BINDING_KIND = 93,
    KHAOZ_GPU_REASON_WORKGROUP_DIMENSION = 94,
    KHAOZ_GPU_REASON_SHADER_PRECISION = 95,
    KHAOZ_GPU_REASON_MSL_SOURCE = 96,
    KHAOZ_GPU_REASON_SHADER_PAYLOAD_MISMATCH = 97,
    KHAOZ_GPU_REASON_SHADER_BINDING_VISIBILITY = 98,
    KHAOZ_GPU_REASON_SHADER_BINDING_DUPLICATE = 99,
    KHAOZ_GPU_REASON_METAL_BINDING_NAMESPACE = 100,
    KHAOZ_GPU_REASON_METAL_BINDING_DUPLICATE = 101,
    KHAOZ_GPU_REASON_COMPUTE_PIPELINE_NOT_BOUND = 102,
    KHAOZ_GPU_REASON_DISPATCH_GROUP_COUNT = 103,
    KHAOZ_GPU_REASON_RESOLVE_SHAPE = 104,
    KHAOZ_GPU_REASON_TIMESTAMP_UNAVAILABLE = 105,
    KHAOZ_GPU_REASON_TIMESTAMP_UNRESOLVED = 106,
    KHAOZ_GPU_REASON_TIMESTAMP_NOT_RECORDING = 107,
    KHAOZ_GPU_REASON_TIMESTAMP_WRONG_RECORDING = 108,
    KHAOZ_GPU_REASON_TIMESTAMP_FINAL_INDEX = 109,
    KHAOZ_GPU_REASON_TIMESTAMP_SEQUENCE = 110,
    KHAOZ_GPU_REASON_TIMESTAMP_INCOMPLETE = 111,
    KHAOZ_GPU_REASON_TIMESTAMP_TAIL_ARMED = 112,
    KHAOZ_GPU_REASON_TIMESTAMP_TAIL_PREFIX = 113,
    KHAOZ_GPU_REASON_TIMESTAMP_MANUAL_ARMED = 114,
    KHAOZ_GPU_REASON_TIMESTAMP_NOT_ENDED = 115,
    KHAOZ_GPU_REASON_TIMESTAMP_OUTPUT = 116,
    KHAOZ_GPU_REASON_DIAGNOSTICS_UNAVAILABLE = 117,
    KHAOZ_GPU_REASON_BACKEND_UNAVAILABLE = 118,
    KHAOZ_GPU_REASON_DIAGNOSTIC_BUDGET = 119,
    KHAOZ_GPU_REASON_TEXTURE_FORMAT_USAGE = 120,
    KHAOZ_GPU_REASON_MULTISAMPLED_TRANSFER_IMAGE = 121,
    KHAOZ_GPU_REASON_METAL_LIBRARY_REJECTED = 122,
    KHAOZ_GPU_REASON_METAL_FUNCTION_MISSING = 123,
    KHAOZ_GPU_REASON_METAL_RENDER_PIPELINE_REJECTED = 124,
    KHAOZ_GPU_REASON_WINDOW_KIND = 125,
    KHAOZ_GPU_REASON_WINDOW_HANDLES = 126,
    KHAOZ_GPU_REASON_WINDOW_KIND_UNSUPPORTED = 127,
    KHAOZ_GPU_REASON_WINDOW_THREAD = 128,
    KHAOZ_GPU_REASON_WINDOW_PRESENTATION_UNAVAILABLE = 129,
    KHAOZ_GPU_REASON_WINDOW_COCOA_UNAVAILABLE = 130,
    KHAOZ_GPU_REASON_WINDOW_SURFACE_UNAVAILABLE = 131,
    KHAOZ_GPU_REASON_WINDOW_PLATFORM_LEASE_UNAVAILABLE = 132,
    KHAOZ_GPU_REASON_WINDOW_INSTANCE_EXTENSION = 133,
    KHAOZ_GPU_REASON_WINDOW_SWAPCHAIN_EXTENSION = 134,
    KHAOZ_GPU_REASON_WINDOW_PRESENT_QUEUE = 135,
    KHAOZ_GPU_REASON_WINDOW_SURFACE_PROFILE = 136,
    KHAOZ_GPU_REASON_WINDOW_ADAPTERS_REJECTED = 137,
    KHAOZ_GPU_REASON_WINDOW_SELECTION_DECLINED = 138,
    KHAOZ_GPU_REASON_WINDOW_FRAME_UNAVAILABLE = 139,
    KHAOZ_GPU_REASON_WINDOW_FRAME_STALE = 140,
    KHAOZ_GPU_REASON_WINDOW_FRAMEBUFFER_OWNED = 141,
    KHAOZ_GPU_REASON_WINDOW_QUEUE_BUSY = 142,
    KHAOZ_GPU_REASON_WINDOW_PRESENT_COMPLETION = 143,
    KHAOZ_GPU_REASON_WINDOW_CLOSE_INCONCLUSIVE = 144,
    KHAOZ_GPU_REASON_SWAPCHAIN_NOT_COPYABLE = 145,
    KHAOZ_GPU_REASON_SWAPCHAIN_NOT_BOUND = 146,
    KHAOZ_GPU_REASON_SWAPCHAIN_COPY_SHAPE = 147,
    KHAOZ_GPU_REASON_WINDOW_COCOA_VIEW_MISSING = 148,
    KHAOZ_GPU_REASON_WINDOW_COCOA_LAYER_UNAVAILABLE = 149,
    KHAOZ_GPU_REASON_WINDOW_COCOA_PRESENTATION_IN_USE = 150,
    KHAOZ_GPU_REASON_PIPELINE_CACHE_SEED = 151,
    KHAOZ_GPU_REASON_WINDOW_SURFACE_LOST = 152,
    KHAOZ_GPU_REASON_VALIDATION_LAYER_MISSING = 153,
}

internal enum khaoz_gpu_loader_entry_point
{
    KHAOZ_GPU_LOADER_ENTRY_POINT_GET_INSTANCE_PROC_ADDR = 0,
    KHAOZ_GPU_LOADER_ENTRY_POINT_CREATE_INSTANCE = 1,
    KHAOZ_GPU_LOADER_ENTRY_POINT_ENUMERATE_INSTANCE_EXTENSIONS = 2,
    KHAOZ_GPU_LOADER_ENTRY_POINT_ENUMERATE_INSTANCE_LAYERS = 3,
}

internal enum khaoz_gpu_pipeline_limit
{
    KHAOZ_GPU_PIPELINE_LIMIT_BOUND_SETS = 0,
    KHAOZ_GPU_PIPELINE_LIMIT_STAGE_SAMPLERS = 1,
    KHAOZ_GPU_PIPELINE_LIMIT_STAGE_UNIFORM_BUFFERS = 2,
    KHAOZ_GPU_PIPELINE_LIMIT_STAGE_STORAGE_BUFFERS = 3,
    KHAOZ_GPU_PIPELINE_LIMIT_STAGE_SAMPLED_IMAGES = 4,
    KHAOZ_GPU_PIPELINE_LIMIT_STAGE_RESOURCES = 5,
    KHAOZ_GPU_PIPELINE_LIMIT_LAYOUT_SAMPLERS = 6,
    KHAOZ_GPU_PIPELINE_LIMIT_LAYOUT_UNIFORM_BUFFERS = 7,
    KHAOZ_GPU_PIPELINE_LIMIT_LAYOUT_STORAGE_BUFFERS = 8,
    KHAOZ_GPU_PIPELINE_LIMIT_LAYOUT_SAMPLED_IMAGES = 9,
    KHAOZ_GPU_PIPELINE_LIMIT_STAGE_STORAGE_IMAGES = 10,
    KHAOZ_GPU_PIPELINE_LIMIT_LAYOUT_STORAGE_IMAGES = 11,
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
    KHAOZ_GPU_KIND_GRAPHICS_PIPELINE = 10,
    KHAOZ_GPU_KIND_FRAMEBUFFER = 11,
    KHAOZ_GPU_KIND_COMPUTE_PROGRAM = 12,
    KHAOZ_GPU_KIND_COMPUTE_PIPELINE = 13,
    KHAOZ_GPU_KIND_TIMESTAMP_POOL = 14,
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

internal partial struct khaoz_gpu_dynamic_offset_refusal
{
    [NativeTypeName("uint64_t")]
    public ulong ring_base;

    [NativeTypeName("uint32_t")]
    public uint range_offset;

    [NativeTypeName("uint32_t")]
    public uint caller_offset;

    [NativeTypeName("uint32_t")]
    public uint range_bytes;

    [NativeTypeName("uint32_t")]
    public uint segment_stride;
}

internal unsafe partial struct khaoz_gpu_refusal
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

    [NativeTypeName("const char *")]
    public sbyte* driver_call;

    public khaoz_gpu_dynamic_offset_refusal dynamic_offset;

    [NativeTypeName("const char *")]
    public sbyte* device_name;
}

internal enum khaoz_gpu_validation_mode
{
    KHAOZ_GPU_VALIDATION_OFF = 0,
    KHAOZ_GPU_VALIDATION_ON = 1,
    KHAOZ_GPU_VALIDATION_STRICT = 2,
    KHAOZ_GPU_VALIDATION_SYNC = 3,
    KHAOZ_GPU_VALIDATION_PROBE = 4,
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

    [NativeTypeName("uint32_t")]
    public uint window_reason;

    [NativeTypeName("uint32_t")]
    public uint api_version;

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

internal partial struct khaoz_gpu_device_desc_v2
{
    public khaoz_gpu_device_desc legacy;

    [NativeTypeName("uint32_t")]
    public uint frames_in_flight;

    [NativeTypeName("uint32_t")]
    public uint reserved;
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

    [NativeTypeName("uint32_t")]
    public uint color_attachment_formats;

    [NativeTypeName("uint32_t")]
    public uint sampled_color_attachment_formats;

    [NativeTypeName("uint32_t")]
    public uint depth_attachment_formats;

    [NativeTypeName("uint32_t")]
    public uint sampled_depth_attachment_formats;

    [NativeTypeName("uint32_t")]
    public uint max_color_attachments;

    [NativeTypeName("uint32_t")]
    public uint max_render_texture_dimension;

    [InlineArray(256)]
    public partial struct _adapter_name_e__FixedBuffer
    {
        public sbyte e0;
    }
}

internal unsafe partial struct khaoz_gpu_device_loss
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint32_t")]
    public uint lost;

    [NativeTypeName("int32_t")]
    public int driver_result;

    [NativeTypeName("const char *")]
    public sbyte* driver_call;

    [NativeTypeName("char[512]")]
    public _detail_e__FixedBuffer detail;

    [InlineArray(512)]
    public partial struct _detail_e__FixedBuffer
    {
        public sbyte e0;
    }
}

internal partial struct khaoz_gpu_device_counters
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint64_t")]
    public ulong frames_begun;

    [NativeTypeName("uint64_t")]
    public ulong drain_count;

    [NativeTypeName("uint64_t")]
    public ulong drain_ns;

    [NativeTypeName("uint64_t")]
    public ulong backpressure_stall_count;

    [NativeTypeName("uint64_t")]
    public ulong backpressure_stall_ns;

    [NativeTypeName("uint64_t")]
    public ulong off_timeline_deferred;

    [NativeTypeName("uint64_t")]
    public ulong off_timeline_outstanding;

    [NativeTypeName("uint64_t")]
    public ulong acquire_wait_count;

    [NativeTypeName("uint64_t")]
    public ulong acquire_wait_ns;
}

internal enum khaoz_gpu_memory_architecture
{
    KHAOZ_GPU_MEMORY_UNKNOWN = 0,
    KHAOZ_GPU_MEMORY_UNIFIED = 1,
    KHAOZ_GPU_MEMORY_DISCRETE = 2,
}

internal partial struct khaoz_gpu_device_memory
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint64_t")]
    public ulong buffer_payload_bytes;

    [NativeTypeName("uint64_t")]
    public ulong texture_payload_bytes;

    [NativeTypeName("uint64_t")]
    public ulong staging_capacity_bytes;

    [NativeTypeName("uint64_t")]
    public ulong peak_payload_bytes;

    [NativeTypeName("uint64_t")]
    public ulong resource_count;

    [NativeTypeName("uint64_t")]
    public ulong committed_bytes;

    [NativeTypeName("uint32_t")]
    public uint architecture;

    [NativeTypeName("uint32_t")]
    public uint live_allocation_count;
}

internal partial struct khaoz_gpu_device_info_v2
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    public khaoz_gpu_device_info legacy;

    [NativeTypeName("uint32_t")]
    public uint max_fragment_storage_buffers;
}

internal enum khaoz_gpu_device_feature
{
    KHAOZ_GPU_FEATURE_COMPLETION_FENCES = 1,
    KHAOZ_GPU_FEATURE_SHADOW_MAPS = 2,
    KHAOZ_GPU_FEATURE_COMPUTE = 4,
    KHAOZ_GPU_FEATURE_EXPLICIT_RESOLVE = 8,
    KHAOZ_GPU_FEATURE_TIMESTAMPS = 16,
}

internal partial struct khaoz_gpu_attachment_sample_counts
{
    [NativeTypeName("uint32_t")]
    public uint color;

    [NativeTypeName("uint32_t")]
    public uint sampled_color;

    [NativeTypeName("uint32_t")]
    public uint depth;

    [NativeTypeName("uint32_t")]
    public uint sampled_depth;
}

internal partial struct khaoz_gpu_device_info_v3
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    public khaoz_gpu_device_info legacy;

    [NativeTypeName("uint32_t")]
    public uint max_fragment_storage_buffers;

    [NativeTypeName("uint32_t")]
    public uint max_storage_buffer_range_bytes;

    [NativeTypeName("uint32_t")]
    public uint features;

    [NativeTypeName("uint32_t")]
    public uint sample_count_mask;

    [NativeTypeName("uint32_t")]
    public uint timestamp_valid_bits;

    [NativeTypeName("uint64_t")]
    public ulong timestamp_period_bits;

    [NativeTypeName("uint32_t")]
    public uint diagnostics_available;

    [NativeTypeName("uint32_t")]
    public uint storage_texture_formats;

    [NativeTypeName("khaoz_gpu_attachment_sample_counts[32]")]
    public _attachment_samples_e__FixedBuffer attachment_samples;

    [InlineArray(32)]
    public partial struct _attachment_samples_e__FixedBuffer
    {
        public khaoz_gpu_attachment_sample_counts e0;
    }
}

internal partial struct khaoz_gpu_device_info_v4
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint32_t")]
    public uint backend;

    [NativeTypeName("uint32_t")]
    public uint reserved;

    public khaoz_gpu_device_info_v3 capabilities;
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

internal partial struct khaoz_gpu_texture_resolve_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("khaoz_gpu_handle")]
    public ulong source;

    [NativeTypeName("khaoz_gpu_handle")]
    public ulong destination;

    [NativeTypeName("uint32_t")]
    public uint preserve_source;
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

internal enum khaoz_gpu_shader_payload_kind
{
    KHAOZ_GPU_SHADER_PAYLOAD_SPIRV = 1,
    KHAOZ_GPU_SHADER_PAYLOAD_MSL = 2,
}

internal enum khaoz_gpu_metal_namespace
{
    KHAOZ_GPU_METAL_NAMESPACE_BUFFER = 0,
    KHAOZ_GPU_METAL_NAMESPACE_TEXTURE = 1,
    KHAOZ_GPU_METAL_NAMESPACE_SAMPLER = 2,
}

internal unsafe partial struct khaoz_gpu_shader_payload
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint32_t")]
    public uint stage;

    [NativeTypeName("uint32_t")]
    public uint kind;

    [NativeTypeName("const void *")]
    public void* bytes;

    [NativeTypeName("const char *")]
    public sbyte* entry_point;

    [NativeTypeName("uint32_t")]
    public uint byte_count;

    [NativeTypeName("uint32_t")]
    public uint entry_point_bytes;

    [NativeTypeName("uint32_t")]
    public uint precise_math;
}

internal partial struct khaoz_gpu_shader_binding_v2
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

    [NativeTypeName("uint32_t")]
    public uint stages;

    [NativeTypeName("uint32_t")]
    public uint metal_index;

    [NativeTypeName("uint32_t")]
    public uint metal_namespace;
}

internal unsafe partial struct khaoz_gpu_compute_program_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("const khaoz_gpu_shader_payload *")]
    public khaoz_gpu_shader_payload* shader;

    [NativeTypeName("const khaoz_gpu_shader_binding_v2 *")]
    public khaoz_gpu_shader_binding_v2* bindings;

    [NativeTypeName("uint32_t")]
    public uint binding_count;

    [NativeTypeName("uint32_t")]
    public uint workgroup_x;

    [NativeTypeName("uint32_t")]
    public uint workgroup_y;

    [NativeTypeName("uint32_t")]
    public uint workgroup_z;
}

internal unsafe partial struct khaoz_gpu_graphics_program_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("const khaoz_gpu_shader_payload *")]
    public khaoz_gpu_shader_payload* vertex;

    [NativeTypeName("const khaoz_gpu_shader_payload *")]
    public khaoz_gpu_shader_payload* fragment;

    [NativeTypeName("const khaoz_gpu_shader_binding_v2 *")]
    public khaoz_gpu_shader_binding_v2* bindings;

    [NativeTypeName("uint32_t")]
    public uint binding_count;
}

internal unsafe partial struct khaoz_gpu_compute_pipeline_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("khaoz_gpu_handle")]
    public ulong program;

    [NativeTypeName("const khaoz_gpu_handle *")]
    public ulong* layouts;

    [NativeTypeName("uint32_t")]
    public uint layout_count;
}

internal partial struct khaoz_gpu_dispatch_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint32_t")]
    public uint group_count_x;

    [NativeTypeName("uint32_t")]
    public uint group_count_y;

    [NativeTypeName("uint32_t")]
    public uint group_count_z;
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

internal enum khaoz_gpu_topology
{
    KHAOZ_GPU_TOPOLOGY_TRIANGLE_LIST = 0,
    KHAOZ_GPU_TOPOLOGY_TRIANGLE_STRIP = 1,
    KHAOZ_GPU_TOPOLOGY_LINE_LIST = 2,
    KHAOZ_GPU_TOPOLOGY_LINE_STRIP = 3,
    KHAOZ_GPU_TOPOLOGY_POINT_LIST = 4,
}

internal enum khaoz_gpu_vertex_format
{
    KHAOZ_GPU_VERTEX_FORMAT_FLOAT1 = 0,
    KHAOZ_GPU_VERTEX_FORMAT_FLOAT2 = 1,
    KHAOZ_GPU_VERTEX_FORMAT_FLOAT3 = 2,
    KHAOZ_GPU_VERTEX_FORMAT_FLOAT4 = 3,
}

internal enum khaoz_gpu_cull
{
    KHAOZ_GPU_CULL_BACK = 0,
    KHAOZ_GPU_CULL_FRONT = 1,
    KHAOZ_GPU_CULL_NONE = 2,
}

internal enum khaoz_gpu_fill
{
    KHAOZ_GPU_FILL_SOLID = 0,
    KHAOZ_GPU_FILL_WIREFRAME = 1,
}

internal enum khaoz_gpu_front_face
{
    KHAOZ_GPU_FRONT_FACE_CLOCKWISE = 0,
    KHAOZ_GPU_FRONT_FACE_COUNTER_CLOCKWISE = 1,
}

internal enum khaoz_gpu_compare
{
    KHAOZ_GPU_COMPARE_NEVER = 0,
    KHAOZ_GPU_COMPARE_LESS = 1,
    KHAOZ_GPU_COMPARE_EQUAL = 2,
    KHAOZ_GPU_COMPARE_LESS_EQUAL = 3,
    KHAOZ_GPU_COMPARE_GREATER = 4,
    KHAOZ_GPU_COMPARE_NOT_EQUAL = 5,
    KHAOZ_GPU_COMPARE_GREATER_EQUAL = 6,
    KHAOZ_GPU_COMPARE_ALWAYS = 7,
}

internal enum khaoz_gpu_blend_factor
{
    KHAOZ_GPU_BLEND_FACTOR_ZERO = 0,
    KHAOZ_GPU_BLEND_FACTOR_ONE = 1,
    KHAOZ_GPU_BLEND_FACTOR_SOURCE_COLOR = 2,
    KHAOZ_GPU_BLEND_FACTOR_INVERSE_SOURCE_COLOR = 3,
    KHAOZ_GPU_BLEND_FACTOR_SOURCE_ALPHA = 4,
    KHAOZ_GPU_BLEND_FACTOR_INVERSE_SOURCE_ALPHA = 5,
    KHAOZ_GPU_BLEND_FACTOR_DESTINATION_COLOR = 6,
    KHAOZ_GPU_BLEND_FACTOR_INVERSE_DESTINATION_COLOR = 7,
    KHAOZ_GPU_BLEND_FACTOR_DESTINATION_ALPHA = 8,
    KHAOZ_GPU_BLEND_FACTOR_INVERSE_DESTINATION_ALPHA = 9,
    KHAOZ_GPU_BLEND_FACTOR_CONSTANT = 10,
    KHAOZ_GPU_BLEND_FACTOR_INVERSE_CONSTANT = 11,
}

internal enum khaoz_gpu_blend_operation
{
    KHAOZ_GPU_BLEND_OPERATION_ADD = 0,
    KHAOZ_GPU_BLEND_OPERATION_SUBTRACT = 1,
    KHAOZ_GPU_BLEND_OPERATION_REVERSE_SUBTRACT = 2,
    KHAOZ_GPU_BLEND_OPERATION_MINIMUM = 3,
    KHAOZ_GPU_BLEND_OPERATION_MAXIMUM = 4,
}

internal enum khaoz_gpu_pipeline_field
{
    KHAOZ_GPU_PIPELINE_FIELD_TOPOLOGY = 0,
    KHAOZ_GPU_PIPELINE_FIELD_VERTEX_FORMAT = 1,
    KHAOZ_GPU_PIPELINE_FIELD_CULL = 2,
    KHAOZ_GPU_PIPELINE_FIELD_FILL = 3,
    KHAOZ_GPU_PIPELINE_FIELD_FRONT_FACE = 4,
    KHAOZ_GPU_PIPELINE_FIELD_COMPARE = 5,
    KHAOZ_GPU_PIPELINE_FIELD_BLEND_FACTOR = 6,
    KHAOZ_GPU_PIPELINE_FIELD_BLEND_OPERATION = 7,
    KHAOZ_GPU_PIPELINE_FIELD_PIXEL_FORMAT = 8,
    KHAOZ_GPU_PIPELINE_FIELD_SAMPLE_COUNT = 9,
    KHAOZ_GPU_PIPELINE_FIELD_DEPTH_CLAMP = 10,
    KHAOZ_GPU_PIPELINE_FIELD_INDEPENDENT_BLEND = 11,
    KHAOZ_GPU_PIPELINE_FIELD_PORTABILITY_STRIDE = 12,
    KHAOZ_GPU_PIPELINE_FIELD_PORTABILITY_ATTRIBUTE = 13,
}

internal partial struct khaoz_gpu_vertex_binding
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint32_t")]
    public uint stride;

    [NativeTypeName("uint32_t")]
    public uint per_instance;
}

internal partial struct khaoz_gpu_vertex_attribute
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint32_t")]
    public uint binding;

    [NativeTypeName("uint32_t")]
    public uint offset;

    [NativeTypeName("uint32_t")]
    public uint format;
}

internal partial struct khaoz_gpu_pipeline_attachment
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint32_t")]
    public uint format;

    [NativeTypeName("uint32_t")]
    public uint blend_enabled;

    [NativeTypeName("uint32_t")]
    public uint source_color;

    [NativeTypeName("uint32_t")]
    public uint destination_color;

    [NativeTypeName("uint32_t")]
    public uint color_operation;

    [NativeTypeName("uint32_t")]
    public uint source_alpha;

    [NativeTypeName("uint32_t")]
    public uint destination_alpha;

    [NativeTypeName("uint32_t")]
    public uint alpha_operation;
}

internal unsafe partial struct khaoz_gpu_graphics_pipeline_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("khaoz_gpu_handle")]
    public ulong program;

    [NativeTypeName("const khaoz_gpu_handle *")]
    public ulong* layouts;

    [NativeTypeName("uint32_t")]
    public uint layout_count;

    [NativeTypeName("const khaoz_gpu_vertex_binding *")]
    public khaoz_gpu_vertex_binding* vertex_bindings;

    [NativeTypeName("uint32_t")]
    public uint vertex_binding_count;

    [NativeTypeName("const khaoz_gpu_vertex_attribute *")]
    public khaoz_gpu_vertex_attribute* vertex_attributes;

    [NativeTypeName("uint32_t")]
    public uint vertex_attribute_count;

    [NativeTypeName("const khaoz_gpu_pipeline_attachment *")]
    public khaoz_gpu_pipeline_attachment* colors;

    [NativeTypeName("uint32_t")]
    public uint color_count;

    [NativeTypeName("uint32_t")]
    public uint has_depth;

    [NativeTypeName("uint32_t")]
    public uint depth_format;

    [NativeTypeName("uint32_t")]
    public uint sample_count;

    [NativeTypeName("uint32_t")]
    public uint topology;

    [NativeTypeName("uint32_t")]
    public uint cull;

    [NativeTypeName("uint32_t")]
    public uint fill;

    [NativeTypeName("uint32_t")]
    public uint front_face;

    [NativeTypeName("uint32_t")]
    public uint depth_clip;

    [NativeTypeName("uint32_t")]
    public uint depth_test;

    [NativeTypeName("uint32_t")]
    public uint depth_write;

    [NativeTypeName("uint32_t")]
    public uint depth_compare;

    [NativeTypeName("float[4]")]
    public _blend_constant_e__FixedBuffer blend_constant;

    [InlineArray(4)]
    public partial struct _blend_constant_e__FixedBuffer
    {
        public float e0;
    }
}

internal unsafe partial struct khaoz_gpu_framebuffer_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("const khaoz_gpu_handle *")]
    public ulong* colors;

    [NativeTypeName("uint32_t")]
    public uint color_count;

    [NativeTypeName("khaoz_gpu_handle")]
    public ulong depth;
}

internal partial struct khaoz_gpu_framebuffer_info
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint32_t")]
    public uint color_count;

    [NativeTypeName("uint32_t[64]")]
    public _color_formats_e__FixedBuffer color_formats;

    [NativeTypeName("uint32_t")]
    public uint depth_format;

    [NativeTypeName("uint32_t")]
    public uint sample_count;

    [InlineArray(64)]
    public partial struct _color_formats_e__FixedBuffer
    {
        public uint e0;
    }
}

internal partial struct khaoz_gpu_attachment_store_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint64_t")]
    public ulong discard_color_mask;

    [NativeTypeName("uint32_t")]
    public uint discard_depth;

    [NativeTypeName("uint32_t")]
    public uint discard_stencil;
}

internal partial struct khaoz_gpu_attachment_clear_state
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint64_t")]
    public ulong consumed_batches;

    [NativeTypeName("uint64_t")]
    public ulong pending_color_mask;

    [NativeTypeName("uint32_t")]
    public uint pending_depth_stencil;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal partial struct khaoz_gpu_color_clear_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint32_t")]
    public uint index;

    public float red;

    public float green;

    public float blue;

    public float alpha;
}

internal partial struct khaoz_gpu_scissor_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint32_t")]
    public uint index;

    [NativeTypeName("uint32_t")]
    public uint x;

    [NativeTypeName("uint32_t")]
    public uint y;

    [NativeTypeName("uint32_t")]
    public uint width;

    [NativeTypeName("uint32_t")]
    public uint height;
}

internal partial struct khaoz_gpu_draw_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint32_t")]
    public uint vertex_count;

    [NativeTypeName("uint32_t")]
    public uint instance_count;

    [NativeTypeName("uint32_t")]
    public uint first_vertex;

    [NativeTypeName("uint32_t")]
    public uint first_instance;
}

internal enum khaoz_gpu_index_format
{
    KHAOZ_GPU_INDEX_UINT16 = 0,
    KHAOZ_GPU_INDEX_UINT32 = 1,
}

internal partial struct khaoz_gpu_draw_indexed_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint32_t")]
    public uint index_count;

    [NativeTypeName("uint32_t")]
    public uint instance_count;

    [NativeTypeName("uint32_t")]
    public uint first_index;

    [NativeTypeName("int32_t")]
    public int vertex_offset;

    [NativeTypeName("uint32_t")]
    public uint first_instance;
}

internal unsafe partial struct khaoz_gpu_trace_arm_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("khaoz_gpu_has_trace_arm")]
    public delegate* unmanaged[Cdecl]<void*, uint> has_arm;

    [NativeTypeName("khaoz_gpu_take_trace_arm")]
    public delegate* unmanaged[Cdecl]<void*, sbyte*> take_arm;

    public void* context;
}

internal enum khaoz_gpu_backend
{
    KHAOZ_GPU_BACKEND_VULKAN = 0,
    KHAOZ_GPU_BACKEND_METAL = 1,
}

internal enum khaoz_gpu_diagnostic_feature
{
    KHAOZ_GPU_DIAGNOSTIC_COMPILER_METADATA = 1,
    KHAOZ_GPU_DIAGNOSTIC_RUNTIME_INVOCATIONS = 2,
    KHAOZ_GPU_DIAGNOSTIC_METAL_EXPLICIT_SETTINGS = 4,
}

internal partial struct khaoz_gpu_device_diagnostic_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    public khaoz_gpu_device_desc legacy;

    [NativeTypeName("uint32_t")]
    public uint backend;

    [NativeTypeName("uint32_t")]
    public uint diagnostic_features;

    [NativeTypeName("uint32_t")]
    public uint frames_in_flight;
}

internal enum khaoz_gpu_window_kind
{
    KHAOZ_GPU_WINDOW_WIN32 = 1,
    KHAOZ_GPU_WINDOW_XLIB = 2,
    KHAOZ_GPU_WINDOW_WAYLAND = 3,
    KHAOZ_GPU_WINDOW_COCOA = 4,
    KHAOZ_GPU_WINDOW_PLATFORM = 5,
}

internal enum khaoz_gpu_window_flag
{
    KHAOZ_GPU_WINDOW_VSYNC = 1,
    KHAOZ_GPU_WINDOW_DRAWABLE_AVAILABLE = 2,
    KHAOZ_GPU_WINDOW_ADMISSION_ONLY = 4,
}

internal enum khaoz_gpu_window_adapter_failure
{
    KHAOZ_GPU_WINDOW_ADAPTER_SWAPCHAIN = 1,
    KHAOZ_GPU_WINDOW_ADAPTER_PRESENT_QUEUE = 2,
    KHAOZ_GPU_WINDOW_ADAPTER_SURFACE_PROFILE = 4,
    KHAOZ_GPU_WINDOW_ADAPTER_PRESENT_COMPLETION = 8,
}

internal partial struct khaoz_gpu_borrowed_window_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint32_t")]
    public uint kind;

    [NativeTypeName("uint32_t")]
    public uint reserved;

    [NativeTypeName("uint64_t")]
    public ulong window;

    [NativeTypeName("uint64_t")]
    public ulong display_or_module;
}

internal partial struct khaoz_gpu_device_windowed_desc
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
    public uint flags;

    [NativeTypeName("uint32_t")]
    public uint reserved;

    public khaoz_gpu_borrowed_window_desc window;

    public khaoz_gpu_device_diagnostic_desc startup;
}

internal enum khaoz_gpu_presentation_flag
{
    KHAOZ_GPU_PRESENTATION_VSYNC = 1,
    KHAOZ_GPU_PRESENTATION_DRAWABLE = 2,
    KHAOZ_GPU_PRESENTATION_CAPTURE_SUPPORTED = 4,
    KHAOZ_GPU_PRESENTATION_CAPTURE_ENABLED = 8,
    KHAOZ_GPU_PRESENTATION_RECREATE_PENDING = 16,
    KHAOZ_GPU_PRESENTATION_SURFACE_LOST = 32,
    KHAOZ_GPU_PRESENTATION_CAPTURE_REQUESTED = 64,
}

internal enum khaoz_gpu_presentation_field
{
    KHAOZ_GPU_PRESENTATION_FIELD_EXTENT = 1,
    KHAOZ_GPU_PRESENTATION_FIELD_VSYNC = 2,
    KHAOZ_GPU_PRESENTATION_FIELD_CAPTURE = 4,
}

internal partial struct khaoz_gpu_presentation_config
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint32_t")]
    public uint fields;

    [NativeTypeName("uint32_t")]
    public uint width;

    [NativeTypeName("uint32_t")]
    public uint height;

    [NativeTypeName("uint32_t")]
    public uint vsync;

    [NativeTypeName("uint32_t")]
    public uint capture;
}

internal partial struct khaoz_gpu_presentation_snapshot
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("khaoz_gpu_handle")]
    public ulong framebuffer;

    [NativeTypeName("uint64_t")]
    public ulong generation;

    [NativeTypeName("uint64_t")]
    public ulong sequence;

    [NativeTypeName("uint64_t")]
    public ulong acquisitions;

    [NativeTypeName("uint64_t")]
    public ulong image_submissions;

    [NativeTypeName("uint64_t")]
    public ulong presents;

    [NativeTypeName("uint32_t")]
    public uint width;

    [NativeTypeName("uint32_t")]
    public uint height;

    [NativeTypeName("uint32_t")]
    public uint format;

    [NativeTypeName("uint32_t")]
    public uint flags;

    [NativeTypeName("int32_t")]
    public int driver_result;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal enum khaoz_gpu_window_instance_feature
{
    KHAOZ_GPU_WINDOW_INSTANCE_SURFACE = 1,
    KHAOZ_GPU_WINDOW_INSTANCE_WIN32 = 2,
    KHAOZ_GPU_WINDOW_INSTANCE_XLIB = 4,
    KHAOZ_GPU_WINDOW_INSTANCE_WAYLAND = 8,
    KHAOZ_GPU_WINDOW_INSTANCE_SYNC_VALIDATION = 16,
}

internal enum khaoz_gpu_window_device_feature
{
    KHAOZ_GPU_WINDOW_DEVICE_SWAPCHAIN = 1,
    KHAOZ_GPU_WINDOW_DEVICE_DYNAMIC_RENDERING = 2,
    KHAOZ_GPU_WINDOW_DEVICE_SYNCHRONIZATION_2 = 4,
    KHAOZ_GPU_WINDOW_DEVICE_TIMELINE_SEMAPHORE = 8,
    KHAOZ_GPU_WINDOW_DEVICE_KHR_PRESENT_FENCE = 16,
    KHAOZ_GPU_WINDOW_DEVICE_EXT_PRESENT_FENCE = 32,
    KHAOZ_GPU_WINDOW_DEVICE_PRESENT_QUEUE_IDLE = 64,
}

internal partial struct khaoz_gpu_presentation_snapshot_v2
{
    public khaoz_gpu_presentation_snapshot legacy;

    [NativeTypeName("uint64_t")]
    public ulong present_attempts;

    [NativeTypeName("int32_t")]
    public int present_result;

    [NativeTypeName("uint32_t")]
    public uint graphics_queue_family;

    [NativeTypeName("uint32_t")]
    public uint present_queue_family;

    [NativeTypeName("uint32_t")]
    public uint driver_id;

    [NativeTypeName("uint32_t")]
    public uint api_version;

    [NativeTypeName("uint32_t")]
    public uint present_mode;

    [NativeTypeName("uint8_t[16]")]
    public _driver_uuid_e__FixedBuffer driver_uuid;

    [NativeTypeName("uint32_t")]
    public uint instance_api_version;

    [NativeTypeName("uint32_t")]
    public uint instance_features;

    [NativeTypeName("uint32_t")]
    public uint device_features;

    [NativeTypeName("uint32_t")]
    public uint supported_mode_count;

    [NativeTypeName("uint32_t[8]")]
    public _supported_modes_e__FixedBuffer supported_modes;

    [InlineArray(16)]
    public partial struct _driver_uuid_e__FixedBuffer
    {
        public byte e0;
    }

    [InlineArray(8)]
    public partial struct _supported_modes_e__FixedBuffer
    {
        public uint e0;
    }
}

internal partial struct khaoz_gpu_timestamp_pool_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint32_t")]
    public uint capacity;
}

internal enum khaoz_gpu_timestamp_operation
{
    KHAOZ_GPU_TIMESTAMP_BEGIN = 0,
    KHAOZ_GPU_TIMESTAMP_WRITE = 1,
    KHAOZ_GPU_TIMESTAMP_END = 2,
    KHAOZ_GPU_TIMESTAMP_ARM_FINAL = 3,
}

internal partial struct khaoz_gpu_timestamp_command_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("khaoz_gpu_handle")]
    public ulong pool;

    [NativeTypeName("uint32_t")]
    public uint operation;

    [NativeTypeName("uint32_t")]
    public uint value;
}

internal unsafe partial struct khaoz_gpu_timestamp_resolve_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("khaoz_gpu_handle")]
    public ulong fence;

    [NativeTypeName("uint64_t *")]
    public ulong* ticks;

    [NativeTypeName("uint32_t")]
    public uint tick_capacity;
}

internal enum khaoz_gpu_timestamp_status
{
    KHAOZ_GPU_TIMESTAMP_PENDING = 0,
    KHAOZ_GPU_TIMESTAMP_READY = 1,
    KHAOZ_GPU_TIMESTAMP_INVALID = 2,
}

internal partial struct khaoz_gpu_timestamp_resolve_result
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint32_t")]
    public uint status;

    [NativeTypeName("uint32_t")]
    public uint written_ticks;

    [NativeTypeName("uint64_t")]
    public ulong period_bits;
}

internal enum khaoz_gpu_diagnostic_read_kind
{
    KHAOZ_GPU_DIAGNOSTIC_CONSTRUCTION_IDENTITY = 0,
    KHAOZ_GPU_DIAGNOSTIC_PIPELINE_METADATA = 1,
}

internal enum khaoz_gpu_diagnostic_status
{
    KHAOZ_GPU_DIAGNOSTIC_AVAILABLE = 0,
    KHAOZ_GPU_DIAGNOSTIC_UNSUPPORTED = 1,
    KHAOZ_GPU_DIAGNOSTIC_INVALID = 2,
}

internal enum khaoz_gpu_diagnostic_reason
{
    KHAOZ_GPU_DIAGNOSTIC_NONE = 0,
    KHAOZ_GPU_DIAGNOSTIC_BACKEND_UNAVAILABLE = 1,
    KHAOZ_GPU_DIAGNOSTIC_NOT_REQUESTED = 2,
    KHAOZ_GPU_DIAGNOSTIC_DEVICE_UNSUPPORTED = 3,
    KHAOZ_GPU_DIAGNOSTIC_CAPTURE_MISSING = 4,
    KHAOZ_GPU_DIAGNOSTIC_QUERY_FAILED = 5,
    KHAOZ_GPU_DIAGNOSTIC_LIMIT_EXCEEDED = 6,
}

internal enum khaoz_gpu_diagnostic_budget_field
{
    KHAOZ_GPU_DIAGNOSTIC_BUDGET_BYTES = 0,
    KHAOZ_GPU_DIAGNOSTIC_BUDGET_EXECUTABLES = 1,
    KHAOZ_GPU_DIAGNOSTIC_BUDGET_STATISTICS_PER_EXECUTABLE = 2,
    KHAOZ_GPU_DIAGNOSTIC_BUDGET_TOTAL_STATISTICS = 3,
    KHAOZ_GPU_DIAGNOSTIC_BUDGET_TEXT_BYTES = 4,
    KHAOZ_GPU_DIAGNOSTIC_BUDGET_COMPILER_FLAGS_BYTES = 5,
    KHAOZ_GPU_DIAGNOSTIC_BUDGET_ENUMERATION_ATTEMPTS = 6,
}

internal unsafe partial struct khaoz_gpu_diagnostic_read_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint32_t")]
    public uint kind;

    [NativeTypeName("uint32_t")]
    public uint byte_capacity;

    [NativeTypeName("uint8_t *")]
    public byte* bytes;

    [NativeTypeName("uint32_t")]
    public uint max_executables;

    [NativeTypeName("uint32_t")]
    public uint max_statistics_per_executable;

    [NativeTypeName("uint32_t")]
    public uint max_total_statistics;

    [NativeTypeName("uint32_t")]
    public uint max_text_utf8_bytes;

    [NativeTypeName("uint32_t")]
    public uint max_compiler_flags_utf8_bytes;

    [NativeTypeName("uint32_t")]
    public uint max_enumeration_attempts;
}

internal partial struct khaoz_gpu_diagnostic_read_result
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint32_t")]
    public uint status;

    [NativeTypeName("uint32_t")]
    public uint reason;

    [NativeTypeName("uint32_t")]
    public uint written_bytes;

    [NativeTypeName("uint32_t")]
    public uint required_bytes;
}

internal enum khaoz_gpu_compiler_count_flag
{
    KHAOZ_GPU_COMPILER_EXECUTABLE_COUNT = 1,
    KHAOZ_GPU_COMPILER_EXECUTABLE_COUNT_COMPLETE = 2,
    KHAOZ_GPU_COMPILER_TOTAL_STATISTICS = 4,
    KHAOZ_GPU_COMPILER_REFUSED_EXECUTABLE_INDEX = 8,
    KHAOZ_GPU_COMPILER_REFUSED_COUNT = 16,
}

internal partial struct khaoz_gpu_compiler_read_counts
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint32_t")]
    public uint flags;

    [NativeTypeName("uint32_t")]
    public uint executable_count;

    [NativeTypeName("uint64_t")]
    public ulong total_statistics;

    [NativeTypeName("uint32_t")]
    public uint refused_executable_index;

    [NativeTypeName("uint32_t")]
    public uint refused_count;
}

internal partial struct khaoz_gpu_device_diagnostic_info
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint32_t")]
    public uint driver_version;

    [NativeTypeName("uint32_t")]
    public uint capture_flags;

    [NativeTypeName("uint8_t[16]")]
    public _adapter_id_e__FixedBuffer adapter_id;

    [InlineArray(16)]
    public partial struct _adapter_id_e__FixedBuffer
    {
        public byte e0;
    }
}

internal partial struct khaoz_gpu_pipeline_cache_info
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint32_t")]
    public uint vendor_id;

    [NativeTypeName("uint32_t")]
    public uint device_id;

    [NativeTypeName("uint32_t")]
    public uint driver_version;

    [NativeTypeName("uint32_t")]
    public uint reserved;

    [NativeTypeName("uint8_t[16]")]
    public _cache_uuid_e__FixedBuffer cache_uuid;

    [NativeTypeName("uint64_t")]
    public ulong required_bytes;

    [NativeTypeName("uint64_t")]
    public ulong written_bytes;

    [InlineArray(16)]
    public partial struct _cache_uuid_e__FixedBuffer
    {
        public byte e0;
    }
}

internal unsafe partial struct khaoz_gpu_pipeline_witness_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("const uint8_t *")]
    public byte* json;

    [NativeTypeName("uint32_t")]
    public uint json_bytes;
}

internal static unsafe partial class KhaozNative
{
    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_device_create([NativeTypeName("const khaoz_gpu_device_desc *")] khaoz_gpu_device_desc* desc, [NativeTypeName("khaoz_gpu_handle *")] ulong* device, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_compute_program_create([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("const khaoz_gpu_compute_program_desc *")] khaoz_gpu_compute_program_desc* desc, [NativeTypeName("khaoz_gpu_handle *")] ulong* program, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_graphics_program_create([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("const khaoz_gpu_graphics_program_desc *")] khaoz_gpu_graphics_program_desc* desc, [NativeTypeName("khaoz_gpu_handle *")] ulong* program, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_compute_pipeline_create([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("const khaoz_gpu_compute_pipeline_desc *")] khaoz_gpu_compute_pipeline_desc* desc, [NativeTypeName("khaoz_gpu_handle *")] ulong* pipeline, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_commands_set_compute_pipeline([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong commands, [NativeTypeName("khaoz_gpu_handle")] ulong pipeline, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_commands_set_compute_resource_set([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong commands, [NativeTypeName("khaoz_gpu_handle")] ulong set, [NativeTypeName("uint32_t")] uint slot, [NativeTypeName("uint32_t")] uint dynamic_offset, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_commands_dispatch([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong commands, [NativeTypeName("const khaoz_gpu_dispatch_desc *")] khaoz_gpu_dispatch_desc* groups, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_graphics_pipeline_create([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("const khaoz_gpu_graphics_pipeline_desc *")] khaoz_gpu_graphics_pipeline_desc* desc, [NativeTypeName("khaoz_gpu_handle *")] ulong* pipeline, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_framebuffer_create([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("const khaoz_gpu_framebuffer_desc *")] khaoz_gpu_framebuffer_desc* desc, [NativeTypeName("khaoz_gpu_handle *")] ulong* framebuffer, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_framebuffer_describe([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong framebuffer, khaoz_gpu_framebuffer_info* info, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_commands_require_recording([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong commands, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_commands_set_framebuffer([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong commands, [NativeTypeName("khaoz_gpu_handle")] ulong framebuffer, [NativeTypeName("const khaoz_gpu_attachment_store_desc *")] khaoz_gpu_attachment_store_desc* stores, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_commands_clear_color([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong commands, [NativeTypeName("const khaoz_gpu_color_clear_desc *")] khaoz_gpu_color_clear_desc* clear, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_commands_clear_depth([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong commands, float depth, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_commands_read_attachment_clear_state([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong commands, khaoz_gpu_attachment_clear_state* state, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_commands_set_pipeline([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong commands, [NativeTypeName("khaoz_gpu_handle")] ulong pipeline, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_commands_set_graphics_resource_set([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong commands, [NativeTypeName("khaoz_gpu_handle")] ulong set, [NativeTypeName("uint32_t")] uint slot, [NativeTypeName("uint32_t")] uint dynamic_offset, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_commands_set_scissor([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong commands, [NativeTypeName("const khaoz_gpu_scissor_desc *")] khaoz_gpu_scissor_desc* rect, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_commands_set_full_scissor([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong commands, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_commands_draw([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong commands, [NativeTypeName("const khaoz_gpu_draw_desc *")] khaoz_gpu_draw_desc* draw, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_commands_set_vertex_buffer([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong commands, [NativeTypeName("khaoz_gpu_handle")] ulong buffer, [NativeTypeName("uint32_t")] uint slot, [NativeTypeName("uint32_t")] uint offset, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_commands_set_index_buffer([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong commands, [NativeTypeName("khaoz_gpu_handle")] ulong buffer, [NativeTypeName("uint32_t")] uint format, [NativeTypeName("uint32_t")] uint offset, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_commands_draw_indexed([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong commands, [NativeTypeName("const khaoz_gpu_draw_indexed_desc *")] khaoz_gpu_draw_indexed_desc* draw, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_device_describe([NativeTypeName("khaoz_gpu_handle")] ulong device, khaoz_gpu_device_info* info, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_device_read_counters([NativeTypeName("khaoz_gpu_handle")] ulong device, khaoz_gpu_device_counters* counters, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_device_read_loss([NativeTypeName("khaoz_gpu_handle")] ulong device, khaoz_gpu_device_loss* loss, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_device_read_memory([NativeTypeName("khaoz_gpu_handle")] ulong device, khaoz_gpu_device_memory* memory, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_device_describe_v2([NativeTypeName("khaoz_gpu_handle")] ulong device, khaoz_gpu_device_info_v2* info, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_device_describe_v3([NativeTypeName("khaoz_gpu_handle")] ulong device, khaoz_gpu_device_info_v3* info, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_device_describe_v4([NativeTypeName("khaoz_gpu_handle")] ulong device, khaoz_gpu_device_info_v4* info, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_device_frame_boundary([NativeTypeName("khaoz_gpu_handle")] ulong device, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_device_frame_boundary_with_trace([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("const khaoz_gpu_trace_arm_desc *")] khaoz_gpu_trace_arm_desc* arm, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_device_wait([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("uint64_t")] ulong timeout_ns, [NativeTypeName("uint32_t *")] uint* completed, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_device_drain_for_close([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("uint64_t")] ulong timeout_ns, khaoz_gpu_refusal* refusal);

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
    public static extern int khaoz_gpu_commands_resolve_texture([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong commands, [NativeTypeName("const khaoz_gpu_texture_resolve_desc *")] khaoz_gpu_texture_resolve_desc* request, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_commands_copy_texture([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong commands, [NativeTypeName("khaoz_gpu_handle")] ulong source, [NativeTypeName("khaoz_gpu_handle")] ulong target, [NativeTypeName("const khaoz_gpu_texture_copy_desc *")] khaoz_gpu_texture_copy_desc* region, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_commands_generate_mipmaps([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong commands, [NativeTypeName("khaoz_gpu_handle")] ulong texture, khaoz_gpu_refusal* refusal);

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

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_device_create_v2([NativeTypeName("const khaoz_gpu_device_diagnostic_desc *")] khaoz_gpu_device_diagnostic_desc* request, [NativeTypeName("khaoz_gpu_handle *")] ulong* device, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_device_read_presentation([NativeTypeName("khaoz_gpu_handle")] ulong device, khaoz_gpu_presentation_snapshot* snapshot, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_device_configure_presentation([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("const khaoz_gpu_presentation_config *")] khaoz_gpu_presentation_config* request, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_commands_copy_swapchain_color([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong commands, [NativeTypeName("khaoz_gpu_handle")] ulong destination, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_device_create_windowed([NativeTypeName("const khaoz_gpu_device_windowed_desc *")] khaoz_gpu_device_windowed_desc* request, [NativeTypeName("khaoz_gpu_handle *")] ulong* device, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_timestamp_pool_create([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("const khaoz_gpu_timestamp_pool_desc *")] khaoz_gpu_timestamp_pool_desc* request, [NativeTypeName("khaoz_gpu_handle *")] ulong* pool, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_commands_timestamps([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong commands, [NativeTypeName("const khaoz_gpu_timestamp_command_desc *")] khaoz_gpu_timestamp_command_desc* request, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_timestamp_try_resolve([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong pool, [NativeTypeName("const khaoz_gpu_timestamp_resolve_desc *")] khaoz_gpu_timestamp_resolve_desc* request, khaoz_gpu_timestamp_resolve_result* result, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_pipeline_read_diagnostics([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong pipeline, [NativeTypeName("const khaoz_gpu_diagnostic_read_desc *")] khaoz_gpu_diagnostic_read_desc* request, khaoz_gpu_diagnostic_read_result* result, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_device_describe_diagnostics([NativeTypeName("khaoz_gpu_handle")] ulong device, khaoz_gpu_device_diagnostic_info* info, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_device_seed_pipeline_cache([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("const uint8_t *")] byte* bytes, [NativeTypeName("uint64_t")] ulong byte_count, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_device_read_pipeline_cache([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("uint8_t *")] byte* bytes, [NativeTypeName("uint64_t")] ulong byte_capacity, khaoz_gpu_pipeline_cache_info* info, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_graphics_pipeline_create_v2([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("const khaoz_gpu_graphics_pipeline_desc *")] khaoz_gpu_graphics_pipeline_desc* desc, [NativeTypeName("const khaoz_gpu_pipeline_witness_desc *")] khaoz_gpu_pipeline_witness_desc* witness, [NativeTypeName("khaoz_gpu_handle *")] ulong* pipeline, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_pipeline_read_budgeted_diagnostics([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong pipeline, [NativeTypeName("const khaoz_gpu_diagnostic_read_desc *")] khaoz_gpu_diagnostic_read_desc* request, khaoz_gpu_diagnostic_read_result* result, khaoz_gpu_compiler_read_counts* counts, khaoz_gpu_refusal* refusal);

    [NativeTypeName("#define KHAOZ_GPU_DESCRIPTOR_VERSION 2u")]
    public const uint KHAOZ_GPU_DESCRIPTOR_VERSION = 2U;

    [NativeTypeName("#define KHAOZ_GPU_ALLOCATION_COUNT_UNKNOWN 0xffffffffu")]
    public const uint KHAOZ_GPU_ALLOCATION_COUNT_UNKNOWN = 0xffffffffU;

    [NativeTypeName("#define KHAOZ_GPU_SHADER_ENTRY_POINT_MAX_BYTES 255u")]
    public const uint KHAOZ_GPU_SHADER_ENTRY_POINT_MAX_BYTES = 255U;

    [NativeTypeName("#define KHAOZ_GPU_MAX_COLOR_ATTACHMENTS 64u")]
    public const uint KHAOZ_GPU_MAX_COLOR_ATTACHMENTS = 64U;

    [NativeTypeName("#define KHAOZ_GPU_PRESENTATION_MODE_CAPACITY 8")]
    public const int KHAOZ_GPU_PRESENTATION_MODE_CAPACITY = 8;

    [NativeTypeName("#define KHAOZ_GPU_DIAGNOSTIC_MAX_BYTES 1048576u")]
    public const uint KHAOZ_GPU_DIAGNOSTIC_MAX_BYTES = 1048576U;
}
