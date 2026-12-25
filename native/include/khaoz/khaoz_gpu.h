#ifndef KHAOZ_GPU_H
#define KHAOZ_GPU_H

#include "khaoz_core.h"

#ifdef __cplusplus
extern "C" {
#endif

#define KHAOZ_GPU_DESCRIPTOR_VERSION 2u

typedef uint64_t khaoz_gpu_handle;

enum khaoz_gpu_reason {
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
    /* For a Metal copy shape mismatch, subject and expected_owner identify destination and source. */
    /* invalid_value and required_usage carry the source and destination formats. */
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
    KHAOZ_GPU_REASON_LOADER_ENTRY_POINT = 25, /* invalid_value: khaoz_gpu_loader_entry_point. */
    KHAOZ_GPU_REASON_LOADER_VERSION = 26,     /* invalid_value: reported instance version below the floor. */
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
    KHAOZ_GPU_REASON_PIPELINE_LAYOUT = 45,   /* driver_result: vkCreatePipelineLayout result. */
    KHAOZ_GPU_REASON_GRAPHICS_PIPELINE = 46, /* driver_result: vkCreateGraphicsPipelines result. */
    /* invalid_value: requested dynamic uniforms, limit: maximum, binding: set layout count. */
    KHAOZ_GPU_REASON_PIPELINE_DYNAMIC_LIMIT = 47,
    /* binding: khaoz_gpu_pipeline_field, invalid_value: the rejected value. */
    KHAOZ_GPU_REASON_PIPELINE_ENUM = 48,
    /* binding: khaoz_gpu_pipeline_field, invalid_value: requested count for the sample count field. */
    KHAOZ_GPU_REASON_PIPELINE_FEATURE = 49,
    /* Logical layout mismatch uses invalid_value for set and binding for the binding index. */
    /* A missing Metal argument sets shader_stage to vertex or fragment. binding and expected_owner are zero. */
    /* For that case expected_kind is khaoz_gpu_metal_namespace or UINT32_MAX outside those namespaces. */
    /* invalid_value is the physical argument index for a missing Metal argument. */
    KHAOZ_GPU_REASON_PIPELINE_BINDINGS = 50,
    /* binding: khaoz_gpu_pipeline_limit, invalid_value: requested count. */
    /* limit: maximum, shader_stage: khaoz_gpu_shader_stage or zero for a whole-layout limit. */
    KHAOZ_GPU_REASON_PIPELINE_DESCRIPTOR_LIMIT = 51,
    /* invalid_value: khaoz_gpu_pixel_format, binding: color attachment index. */
    KHAOZ_GPU_REASON_PIPELINE_COLOR_BLEND = 52,
    KHAOZ_GPU_REASON_FRAMEBUFFER_EMPTY = 53,
    /* subject: texture, binding: color index or UINT32_MAX for depth. */
    KHAOZ_GPU_REASON_FRAMEBUFFER_SHAPE = 54,
    /* subject and binding as above, invalid_value: actual usage, required_usage: attachment usage. */
    KHAOZ_GPU_REASON_FRAMEBUFFER_VIEW = 55,
    KHAOZ_GPU_REASON_FRAMEBUFFER_NOT_BOUND = 56,
    KHAOZ_GPU_REASON_DEPTH_ATTACHMENT_MISSING = 57,
    /* invalid_value: attempted color attachment index. */
    KHAOZ_GPU_REASON_COLOR_ATTACHMENT_INDEX = 58,
    /* invalid_value: requested color count, limit: maximum color count. */
    KHAOZ_GPU_REASON_FRAMEBUFFER_COLOR_COUNT = 59,
    /* subject: duplicated texture token, binding: later color attachment index. */
    KHAOZ_GPU_REASON_FRAMEBUFFER_DUPLICATE_ATTACHMENT = 60,
    /* invalid_value: extent on the offending axis, binding: zero for width or one for height, limit: axis maximum. */
    KHAOZ_GPU_REASON_FRAMEBUFFER_EXTENT = 61,
    KHAOZ_GPU_REASON_GRAPHICS_PIPELINE_NOT_BOUND = 62,
    /* binding: color index, UINT32_MAX for depth, UINT32_MAX-1 for color count. */
    /* required_usage: pipeline value, invalid_value: framebuffer value. UINT32_MAX denotes absent depth. */
    KHAOZ_GPU_REASON_PIPELINE_FRAMEBUFFER = 63,
    /* binding: set slot. */
    KHAOZ_GPU_REASON_DRAW_SET_INCOMPATIBLE = 64,
    /* invalid_value: requested set slot or scissor index. */
    KHAOZ_GPU_REASON_DRAW_SET_SLOT = 65,
    KHAOZ_GPU_REASON_SCISSOR_INDEX = 66,
    KHAOZ_GPU_REASON_SCISSOR_COORDINATE = 67,
    /* binding: set slot, invalid_value: requested dynamic offset. */
    KHAOZ_GPU_REASON_DRAW_DYNAMIC_ELEMENT = 68,
    /* dynamic_offset: offset window, limit: alignment, binding: set, shader_stage: binding. */
    /* Legacy unringed draw fields retain invalid_value: caller offset, expected_owner: range offset, */
    /* actual_owner: range bytes and subject: buffer bytes. */
    KHAOZ_GPU_REASON_DRAW_DYNAMIC_ALIGNMENT = 69,
    KHAOZ_GPU_REASON_DRAW_DYNAMIC_RANGE = 70,
    /* binding: missing set slot. */
    KHAOZ_GPU_REASON_DRAW_SET_MISSING = 71,
    /* binding: set slot, shader_stage: resource index within the set. */
    KHAOZ_GPU_REASON_DRAW_ATTACHMENT_SAMPLED = 72,
    /* binding: missing vertex slot. */
    KHAOZ_GPU_REASON_DRAW_VERTEX_NOT_BOUND = 73,
    KHAOZ_GPU_REASON_DRAW_INDEX_NOT_BOUND = 74,
    /* invalid_value: requested vertex slot, limit: highest bindable slot. */
    KHAOZ_GPU_REASON_VERTEX_SLOT = 75,
    /* invalid_value: buffer usage flags, required_usage: vertex or index usage. */
    KHAOZ_GPU_REASON_GEOMETRY_BUFFER_USAGE = 76,
    /* invalid_value: requested byte offset. */
    KHAOZ_GPU_REASON_GEOMETRY_OFFSET = 77,
    /* invalid_value: requested index format. */
    KHAOZ_GPU_REASON_INDEX_FORMAT = 78,
    /* invalid_value: index count, binding: first index, limit: remaining buffer bytes. */
    KHAOZ_GPU_REASON_DRAW_INDEX_RANGE = 79,
    /* binding: vertex shader input location. */
    KHAOZ_GPU_REASON_VERTEX_INPUT_MISSING = 80,
    KHAOZ_GPU_REASON_VERTEX_INPUT_TYPE = 81,
    /* binding: vertex stream slot. */
    KHAOZ_GPU_REASON_VERTEX_FETCH_RANGE = 82,
    /* binding: vertex attribute location, invalid_value: offset in bytes. */
    KHAOZ_GPU_REASON_VERTEX_ATTRIBUTE_ALIGNMENT = 83,
    /* binding: vertex stream slot, invalid_value: stride in bytes. */
    KHAOZ_GPU_REASON_VERTEX_STRIDE_ALIGNMENT = 84,
    /* invalid_value: SPIR-V opcode unavailable for default vertex input array specialization. */
    KHAOZ_GPU_REASON_VERTEX_SPEC_CONSTANT_UNSUPPORTED = 85,
    /* subject: texture, invalid_value: mip levels, required_usage: staging flag, binding: image missing flag. */
    KHAOZ_GPU_REASON_MIP_CHAIN_REQUIRED = 86,
    /* subject is the reentered device or the delivering device a sink attempted to destroy. */
    KHAOZ_GPU_REASON_VALIDATION_REENTRY = 87,
    /* The device cannot execute this operation. No Vulkan result is attached. */
    KHAOZ_GPU_REASON_DEVICE_STATE = 88,
    KHAOZ_GPU_REASON_LOADER_VERSION_EXPORT = 89,
    /* shader_stage: supplied stage, expected_kind: required stage. */
    KHAOZ_GPU_REASON_SHADER_STAGE = 90,
    /* shader_stage: owning stage, invalid_value: payload kind. */
    KHAOZ_GPU_REASON_SHADER_PAYLOAD = 91,
    /* shader_stage: owning stage, invalid_value: entry name size in bytes. */
    KHAOZ_GPU_REASON_SHADER_ENTRY_POINT = 92,
    /* Bindings carry expected_owner (set), binding (slot), shader_stage (visibility), and actual_kind. */
    KHAOZ_GPU_REASON_SHADER_BINDING_KIND = 93,
    /* shader_stage: compute, binding: zero-based axis, invalid_value: requested dimension. */
    KHAOZ_GPU_REASON_WORKGROUP_DIMENSION = 94,
    /* shader_stage: owning stage, invalid_value: precision flag. */
    KHAOZ_GPU_REASON_SHADER_PRECISION = 95,
    /* shader_stage: owning stage, invalid_value: source size in bytes. */
    KHAOZ_GPU_REASON_MSL_SOURCE = 96,
    /* shader_stage: owning stage, invalid_value: payload kind, expected_kind: required payload kind. */
    KHAOZ_GPU_REASON_SHADER_PAYLOAD_MISMATCH = 97,
    /* Metal pipeline admission uses shader_stage for required stages and invalid_value for declared stages. */
    KHAOZ_GPU_REASON_SHADER_BINDING_VISIBILITY = 98,
    KHAOZ_GPU_REASON_SHADER_BINDING_DUPLICATE = 99,
    /* Metal binding refusals also carry expected_kind: supplied namespace, invalid_value: argument index. */
    /* A dispatch namespace mismatch takes the kind and location from the active shader binding. */
    KHAOZ_GPU_REASON_METAL_BINDING_NAMESPACE = 100,
    KHAOZ_GPU_REASON_METAL_BINDING_DUPLICATE = 101,
    KHAOZ_GPU_REASON_COMPUTE_PIPELINE_NOT_BOUND = 102,
    /* binding: zero-based axis, invalid_value: group count, limit: maximum, shader_stage: Compute. */
    KHAOZ_GPU_REASON_DISPATCH_GROUP_COUNT = 103,
    /* subject: destination texture. The record identifies both textures. */
    KHAOZ_GPU_REASON_RESOLVE_SHAPE = 104,
    /* Timestamp state reasons identify the pool in subject. */
    KHAOZ_GPU_REASON_TIMESTAMP_UNAVAILABLE = 105,
    KHAOZ_GPU_REASON_TIMESTAMP_UNRESOLVED = 106,
    KHAOZ_GPU_REASON_TIMESTAMP_NOT_RECORDING = 107,
    /* limit: requested recording id. */
    KHAOZ_GPU_REASON_TIMESTAMP_WRONG_RECORDING = 108,
    /* invalid_value: supplied index, binding: final index, required_usage: count. */
    KHAOZ_GPU_REASON_TIMESTAMP_FINAL_INDEX = 109,
    KHAOZ_GPU_REASON_TIMESTAMP_SEQUENCE = 110,
    KHAOZ_GPU_REASON_TIMESTAMP_INCOMPLETE = 111,
    KHAOZ_GPU_REASON_TIMESTAMP_TAIL_ARMED = 112,
    KHAOZ_GPU_REASON_TIMESTAMP_TAIL_PREFIX = 113,
    KHAOZ_GPU_REASON_TIMESTAMP_MANUAL_ARMED = 114,
    KHAOZ_GPU_REASON_TIMESTAMP_NOT_ENDED = 115,
    /* invalid_value: supplied span length, limit: required tick count. */
    KHAOZ_GPU_REASON_TIMESTAMP_OUTPUT = 116,
    /* binding: diagnostic reason, invalid_value: frozen features or read kind. */
    KHAOZ_GPU_REASON_DIAGNOSTICS_UNAVAILABLE = 117,
    /* invalid_value: selected khaoz_gpu_backend. */
    KHAOZ_GPU_REASON_BACKEND_UNAVAILABLE = 118,
    /* subject: pipeline, binding: khaoz_gpu_diagnostic_budget_field, invalid_value: supplied value, limit: maximum. */
    KHAOZ_GPU_REASON_DIAGNOSTIC_BUDGET = 119,
    /* invalid_value: requested pixel format, required_usage: requested texture usage. */
    KHAOZ_GPU_REASON_TEXTURE_FORMAT_USAGE = 120,
    KHAOZ_GPU_REASON_MULTISAMPLED_TRANSFER_IMAGE = 121,
    /* Metal library rejection identifies the stage in shader_stage and the native operation in driver_call. */
    /* invalid_value is one when the native error is present and zero otherwise. */
    /* driver_result is the native error code when present and zero otherwise. */
    KHAOZ_GPU_REASON_METAL_LIBRARY_REJECTED = 122,
    /* Missing Metal function: shader_stage identifies the stage and driver_call names the lookup operation. */
    /* The lookup provides no native error. invalid_value and driver_result are zero. */
    KHAOZ_GPU_REASON_METAL_FUNCTION_MISSING = 123,
    /* Metal pipeline rejection uses the same operation, diagnostic presence and error fields as library rejection. */
    /* shader_stage is zero for the whole pipeline. */
    KHAOZ_GPU_REASON_METAL_RENDER_PIPELINE_REJECTED = 124,
    /* actual_kind: window tag. invalid_value: backend at dispatch. */
    /* Private host mismatches set expected_kind to the required kind and leave invalid_value zero. */
    KHAOZ_GPU_REASON_WINDOW_KIND = 125,
    /* actual_kind: window tag. invalid_value: backend. */
    /* The pair is incomplete, unrepresentable or fails host validation, or the platform token names no live window. */
    KHAOZ_GPU_REASON_WINDOW_HANDLES = 126,
    /* actual_kind: wire window kind, invalid_value: GPU backend. */
    KHAOZ_GPU_REASON_WINDOW_KIND_UNSUPPORTED = 127,
    /* actual_kind: window kind. invalid_value: backend at dispatch, zero for private host refusals. */
    KHAOZ_GPU_REASON_WINDOW_THREAD = 128,
    /* actual_kind: window tag. invalid_value: GPU backend. */
    KHAOZ_GPU_REASON_WINDOW_PRESENTATION_UNAVAILABLE = 129,
    /* actual_kind: Cocoa kind. invalid_value: GPU backend at dispatch, zero for private host refusals. */
    KHAOZ_GPU_REASON_WINDOW_COCOA_UNAVAILABLE = 130,
    /* actual_kind: private host kind. */
    KHAOZ_GPU_REASON_WINDOW_SURFACE_UNAVAILABLE = 131,
    /* actual_kind: platform token tag. invalid_value: GPU backend at dispatch, zero for private host refusals. */
    /* The window has no presentation handles or is already leased, or a platform call is active on this thread. */
    /* A library without the platform domain refuses every platform token. */
    KHAOZ_GPU_REASON_WINDOW_PLATFORM_LEASE_UNAVAILABLE = 132,
    /* actual_kind carries the window kind. invalid_value is 1 for VK_KHR_surface and 2 for platform WSI. */
    KHAOZ_GPU_REASON_WINDOW_INSTANCE_EXTENSION = 133,
    /* actual_kind carries the window kind for these adapter admission refusals. */
    KHAOZ_GPU_REASON_WINDOW_SWAPCHAIN_EXTENSION = 134,
    KHAOZ_GPU_REASON_WINDOW_PRESENT_QUEUE = 135,
    KHAOZ_GPU_REASON_WINDOW_SURFACE_PROFILE = 136,
    /* actual_kind is the window kind and invalid_value is the set of khaoz_gpu_window_adapter_failure flags. */
    KHAOZ_GPU_REASON_WINDOW_ADAPTERS_REJECTED = 137,
    /* actual_kind is the window kind. At least one candidate admitted the surface before selection declined. */
    KHAOZ_GPU_REASON_WINDOW_SELECTION_DECLINED = 138,
    /* subject is the device-owned framebuffer with no acquired image. */
    KHAOZ_GPU_REASON_WINDOW_FRAME_UNAVAILABLE = 139,
    /* subject is the recording. dynamic_offset.ring_base is its bound sequence. */
    /* limit is the current publication sequence. */
    KHAOZ_GPU_REASON_WINDOW_FRAME_STALE = 140,
    /* subject is the framebuffer token owned by the device. */
    KHAOZ_GPU_REASON_WINDOW_FRAMEBUFFER_OWNED = 141,
    /* subject is the window device. */
    KHAOZ_GPU_REASON_WINDOW_QUEUE_BUSY = 142,
    /* Reserved. An adapter without present fences opens and waits for the present queue to go idle. */
    KHAOZ_GPU_REASON_WINDOW_PRESENT_COMPLETION = 143,
    /* The device and window lease remain live. */
    /* subject is the device. actual_kind, driver_call and driver_result identify the close failure. */
    /* A registry allocation failure reports detach_device. */
    /* For Cocoa, driver_call identifies the pending cleanup and driver_result carries any latched Metal error. */
    KHAOZ_GPU_REASON_WINDOW_CLOSE_INCONCLUSIVE = 144,
    KHAOZ_GPU_REASON_SWAPCHAIN_NOT_COPYABLE = 145,
    /* subject is the command list that has not bound the currently acquired image. */
    KHAOZ_GPU_REASON_SWAPCHAIN_NOT_BOUND = 146,
    /* subject is the destination. limit, invalid_value and actual_kind are the source width, height and format. */
    KHAOZ_GPU_REASON_SWAPCHAIN_COPY_SHAPE = 147,
    /* actual_kind is Cocoa and invalid_value is the Metal backend. */
    /* driver_call contains the Cocoa selector or operation. */
    KHAOZ_GPU_REASON_WINDOW_COCOA_VIEW_MISSING = 148,
    KHAOZ_GPU_REASON_WINDOW_COCOA_LAYER_UNAVAILABLE = 149,
    /* actual_kind is Cocoa and invalid_value is Metal. The existing presentation owner keeps custody. */
    KHAOZ_GPU_REASON_WINDOW_COCOA_PRESENTATION_IN_USE = 150,
    /* driver_result: vkCreatePipelineCache result. The device stays usable and starts with an empty cache. */
    KHAOZ_GPU_REASON_PIPELINE_CACHE_SEED = 151,
    /* The frame boundary that meets a lost window surface succeeds and gives this reason once. */
    /* subject is the device. actual_kind is the window kind. driver_call and driver_result report the loss. */
    KHAOZ_GPU_REASON_WINDOW_SURFACE_LOST = 152,
    /* The loader lists no Khronos validation layer. VALIDATION stays for a layer that is there and fails. */
    KHAOZ_GPU_REASON_VALIDATION_LAYER_MISSING = 153
};

enum khaoz_gpu_loader_entry_point {
    KHAOZ_GPU_LOADER_ENTRY_POINT_GET_INSTANCE_PROC_ADDR = 0,
    KHAOZ_GPU_LOADER_ENTRY_POINT_CREATE_INSTANCE = 1,
    KHAOZ_GPU_LOADER_ENTRY_POINT_ENUMERATE_INSTANCE_EXTENSIONS = 2,
    KHAOZ_GPU_LOADER_ENTRY_POINT_ENUMERATE_INSTANCE_LAYERS = 3
};

enum khaoz_gpu_pipeline_limit {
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
    KHAOZ_GPU_PIPELINE_LIMIT_LAYOUT_STORAGE_IMAGES = 11
};

enum khaoz_gpu_kind {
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
    KHAOZ_GPU_KIND_TIMESTAMP_POOL = 14
};

enum khaoz_gpu_buffer_usage {
    KHAOZ_GPU_BUFFER_VERTEX = 1,
    KHAOZ_GPU_BUFFER_INDEX = 2,
    KHAOZ_GPU_BUFFER_UNIFORM = 4,
    KHAOZ_GPU_BUFFER_STRUCTURED_READ = 8,
    KHAOZ_GPU_BUFFER_STRUCTURED_WRITE = 16,
    KHAOZ_GPU_BUFFER_INDIRECT = 32,
    KHAOZ_GPU_BUFFER_DYNAMIC = 64,
    KHAOZ_GPU_BUFFER_STAGING = 128
};

enum khaoz_gpu_map_mode { KHAOZ_GPU_MAP_READ = 0, KHAOZ_GPU_MAP_WRITE = 1, KHAOZ_GPU_MAP_READ_WRITE = 2 };

typedef struct khaoz_gpu_dynamic_offset_refusal {
    uint64_t ring_base;
    uint32_t range_offset;
    uint32_t caller_offset;
    uint32_t range_bytes;
    /* Ring segment stride, zero when absent, or buffer bytes for the legacy unringed draw. */
    uint32_t segment_stride;
} khaoz_gpu_dynamic_offset_refusal;

/* A call that a device loss turns into nothing returns KHAOZ_OK with reason DEVICE_LOST in this record. */
/* DEVICE_LOST always gives driver_call and driver_result of the first call that reported the loss. */
typedef struct khaoz_gpu_refusal {
    uint32_t reason;
    int32_t driver_result;
    khaoz_gpu_handle subject;
    khaoz_gpu_handle expected_owner;
    khaoz_gpu_handle actual_owner;
    uint32_t expected_kind;
    uint32_t actual_kind;
    uint32_t existing_map_mode;
    uint32_t requested_map_mode;
    uint32_t invalid_value;
    uint32_t shader_stage;
    uint32_t binding;
    uint32_t required_usage;
    uint64_t limit;
    /* Static UTF-8 operation name when driver_result comes from a native call. Otherwise NULL. */
    const char* driver_call;
    khaoz_gpu_dynamic_offset_refusal dynamic_offset;
    /* UTF-8 name of a Metal device that could not create its command queue. Otherwise NULL. */
    /* The library owns the text. It lasts until the calling thread ends or has the next such refusal. */
    const char* device_name;
} khaoz_gpu_refusal;

enum khaoz_gpu_validation_mode {
    KHAOZ_GPU_VALIDATION_OFF = 0,
    KHAOZ_GPU_VALIDATION_ON = 1,
    KHAOZ_GPU_VALIDATION_STRICT = 2,
    KHAOZ_GPU_VALIDATION_SYNC = 3,
    /* Support-check creation skips validation and layer enumeration. */
    KHAOZ_GPU_VALIDATION_PROBE = 4
};

enum khaoz_gpu_adapter_class {
    KHAOZ_GPU_ADAPTER_OTHER = 0,
    KHAOZ_GPU_ADAPTER_INTEGRATED = 1,
    KHAOZ_GPU_ADAPTER_DISCRETE = 2,
    KHAOZ_GPU_ADAPTER_VIRTUAL = 3,
    KHAOZ_GPU_ADAPTER_CPU = 4
};

typedef struct khaoz_gpu_adapter {
    const char* name;
    const char* rejection;
    uint8_t persistent_id[16];
    uint32_t adapter_class;
    uint32_t software_adapter;
    /* Zero outside window admission, or the window-specific rejection for this adapter. */
    uint32_t window_reason;
    /* The packed Vulkan version the adapter supports. */
    uint32_t api_version;
} khaoz_gpu_adapter;

/* The adapter array and its strings are borrowed only during selection. Return -1 to decline all candidates. */
/* A selector takes precedence over adapter_name and may create another device. */
typedef int32_t(KHAOZ_CALL* khaoz_gpu_select_adapter)(const khaoz_gpu_adapter* adapters, uint32_t count, void* context);

/* The sink and context remain valid through device destruction. */
/* Messages are delivered at blocking API boundaries. */
/* The sink borrows the text during delivery. */
/* Reentry on the delivering thread and device refuses with KHAOZ_GPU_REASON_VALIDATION_REENTRY. */
/* GPU calls from a sink defer exit delivery until a blocking API boundary or teardown. */
/* Destroying a device from a sink refuses with VALIDATION_REENTRY if its delivery is active or busy. */
typedef void(KHAOZ_CALL* khaoz_gpu_validation_sink)(void* context, uint32_t is_error, int32_t message_id,
                                                    const char* message_name, const char* diagnostic);

typedef struct khaoz_gpu_device_desc {
    uint32_t size;
    uint32_t version;
    uint32_t validation;
    const char* adapter_name;
    khaoz_gpu_select_adapter select_adapter;
    void* selection_context;
    khaoz_gpu_validation_sink validation_sink;
    void* validation_context;
} khaoz_gpu_device_desc;

/* Pass legacy with size set to sizeof(khaoz_gpu_device_desc_v2) to freeze frame depth. */
typedef struct khaoz_gpu_device_desc_v2 {
    khaoz_gpu_device_desc legacy;
    uint32_t frames_in_flight;
    uint32_t reserved;
} khaoz_gpu_device_desc_v2;

typedef struct khaoz_gpu_device_info {
    char adapter_name[256];
    uint32_t validation_armed;
    uint32_t validation_errors;
    uint32_t software_adapter;
    uint32_t device_lost;
    uint32_t sampler_anisotropy;
    uint32_t sampler_lod_bias;
    uint32_t shader_float_controls;
    /* Format mask bits are indexed by khaoz_gpu_pixel_format. */
    uint32_t color_attachment_formats;
    uint32_t sampled_color_attachment_formats;
    uint32_t depth_attachment_formats;
    uint32_t sampled_depth_attachment_formats;
    uint32_t max_color_attachments;
    uint32_t max_render_texture_dimension;
} khaoz_gpu_device_info;

typedef struct khaoz_gpu_device_loss {
    uint32_t size;
    uint32_t version;
    uint32_t lost;
    int32_t driver_result;
    /* Static UTF-8 name of the first call that reported the loss. NULL on a live device. */
    const char* driver_call;
    /* Null-terminated UTF-8 driver description. Empty when the driver gives none. */
    char detail[512];
} khaoz_gpu_device_loss;

typedef struct khaoz_gpu_device_counters {
    uint32_t size;
    uint32_t version;
    uint64_t frames_begun;
    uint64_t drain_count;
    uint64_t drain_ns;
    uint64_t backpressure_stall_count;
    uint64_t backpressure_stall_ns;
    uint64_t off_timeline_deferred;
    uint64_t off_timeline_outstanding;
    uint64_t acquire_wait_count;
    uint64_t acquire_wait_ns;
} khaoz_gpu_device_counters;

enum khaoz_gpu_memory_architecture {
    KHAOZ_GPU_MEMORY_UNKNOWN = 0,
    KHAOZ_GPU_MEMORY_UNIFIED = 1,
    KHAOZ_GPU_MEMORY_DISCRETE = 2
};

/* The live_allocation_count of a backend that has no such number. */
#define KHAOZ_GPU_ALLOCATION_COUNT_UNKNOWN 0xffffffffu

/* Payload counts what the caller asked for. committed_bytes counts what the driver gave. Never add them. */
typedef struct khaoz_gpu_device_memory {
    uint32_t size;
    uint32_t version;
    uint64_t buffer_payload_bytes;
    uint64_t texture_payload_bytes;
    /* Staging and uniform ring bytes. They overlap the payload of the same resources. */
    uint64_t staging_capacity_bytes;
    uint64_t peak_payload_bytes;
    uint64_t resource_count;
    /* Vulkan gives its vkAllocateMemory blocks. Metal gives MTLDevice.currentAllocatedSize. */
    uint64_t committed_bytes;
    uint32_t architecture;
    /* The vkAllocateMemory blocks behind committed_bytes. Metal has no such number. */
    uint32_t live_allocation_count;
} khaoz_gpu_device_memory;

typedef struct khaoz_gpu_device_info_v2 {
    uint32_t size;
    uint32_t version;
    khaoz_gpu_device_info legacy;
    uint32_t max_fragment_storage_buffers;
} khaoz_gpu_device_info_v2;

enum khaoz_gpu_device_feature {
    KHAOZ_GPU_FEATURE_COMPLETION_FENCES = 1,
    KHAOZ_GPU_FEATURE_SHADOW_MAPS = 2,
    KHAOZ_GPU_FEATURE_COMPUTE = 4,
    KHAOZ_GPU_FEATURE_EXPLICIT_RESOLVE = 8,
    KHAOZ_GPU_FEATURE_TIMESTAMPS = 16
};

typedef struct khaoz_gpu_attachment_sample_counts {
    /* A sample count is present when its numerical value is set as a bit. */
    uint32_t color;
    uint32_t sampled_color;
    uint32_t depth;
    uint32_t sampled_depth;
} khaoz_gpu_attachment_sample_counts;

typedef struct khaoz_gpu_device_info_v3 {
    uint32_t size;
    uint32_t version;
    khaoz_gpu_device_info legacy;
    uint32_t max_fragment_storage_buffers;
    uint32_t max_storage_buffer_range_bytes;
    uint32_t features;
    /* Bit values are sample counts supported across the engine's render targets. */
    uint32_t sample_count_mask;
    uint32_t timestamp_valid_bits;
    /* Vulkan reports a fixed nonzero IEEE binary64 nanosecond period when timestamps are supported. */
    /* Supported Metal timestamps have 64 valid bits and a zero device-wide period. */
    /* A Ready Metal resolve carries its calibrated period. */
    uint64_t timestamp_period_bits;
    /* Nonzero when the selected device can capture pipeline executable statistics. */
    uint32_t diagnostics_available;
    uint32_t storage_texture_formats;
    /* Indexed by khaoz_gpu_pixel_format, with zero masks for unsupported formats. */
    khaoz_gpu_attachment_sample_counts attachment_samples[32];
} khaoz_gpu_device_info_v3;

typedef struct khaoz_gpu_device_info_v4 {
    uint32_t size;
    uint32_t version;
    /* A khaoz_gpu_backend value for the device that owns the token. */
    uint32_t backend;
    uint32_t reserved;
    khaoz_gpu_device_info_v3 capabilities;
} khaoz_gpu_device_info_v4;

typedef struct khaoz_gpu_buffer_desc {
    uint32_t size;
    uint32_t version;
    uint32_t size_bytes;
    uint32_t usage;
} khaoz_gpu_buffer_desc;

enum khaoz_gpu_pixel_format {
    KHAOZ_GPU_FORMAT_RGBA8_UNORM = 0,
    KHAOZ_GPU_FORMAT_R32_FLOAT = 1,
    KHAOZ_GPU_FORMAT_D32_FLOAT_S8_UINT = 2,
    KHAOZ_GPU_FORMAT_D24_UNORM_S8_UINT = 3,
    KHAOZ_GPU_FORMAT_R8_UNORM = 4,
    KHAOZ_GPU_FORMAT_BGRA8_UNORM = 5,
    KHAOZ_GPU_FORMAT_RGBA16_FLOAT = 6,
    KHAOZ_GPU_FORMAT_RG16_FLOAT = 7,
    KHAOZ_GPU_FORMAT_RGBA32_FLOAT = 8
};

enum khaoz_gpu_texture_usage {
    KHAOZ_GPU_TEXTURE_SAMPLED = 1,
    KHAOZ_GPU_TEXTURE_RENDER_TARGET = 2,
    KHAOZ_GPU_TEXTURE_DEPTH_STENCIL = 4,
    KHAOZ_GPU_TEXTURE_STAGING = 8,
    KHAOZ_GPU_TEXTURE_CUBEMAP = 16,
    KHAOZ_GPU_TEXTURE_GENERATE_MIPMAPS = 32,
    KHAOZ_GPU_TEXTURE_STORAGE = 64
};

enum khaoz_gpu_sampler_filter {
    KHAOZ_GPU_FILTER_POINT = 0,
    KHAOZ_GPU_FILTER_LINEAR = 1,
    KHAOZ_GPU_FILTER_ANISOTROPIC = 2
};

enum khaoz_gpu_sampler_address {
    KHAOZ_GPU_ADDRESS_WRAP = 0,
    KHAOZ_GPU_ADDRESS_MIRROR = 1,
    KHAOZ_GPU_ADDRESS_CLAMP = 2,
    KHAOZ_GPU_ADDRESS_BORDER = 3
};

typedef struct khaoz_gpu_texture_desc {
    uint32_t size;
    uint32_t version;
    uint32_t width;
    uint32_t height;
    uint32_t mip_levels;
    uint32_t array_layers;
    uint32_t format;
    uint32_t usage;
    uint32_t sample_count;
    uint32_t is_array;
} khaoz_gpu_texture_desc;

typedef struct khaoz_gpu_texture_region {
    uint32_t size;
    uint32_t version;
    uint32_t mip_level;
    uint32_t array_layer;
    uint32_t x;
    uint32_t y;
    uint32_t width;
    uint32_t height;
} khaoz_gpu_texture_region;

typedef struct khaoz_gpu_texture_copy_desc {
    uint32_t size;
    uint32_t version;
    uint32_t source_mip;
    uint32_t source_layer;
    uint32_t target_mip;
    uint32_t target_layer;
    uint32_t width;
    uint32_t height;
} khaoz_gpu_texture_copy_desc;

typedef struct khaoz_gpu_texture_resolve_desc {
    uint32_t size;
    uint32_t version;
    khaoz_gpu_handle source;
    khaoz_gpu_handle destination;
    /* One preserves all source samples. Zero allows discarding them. */
    uint32_t preserve_source;
} khaoz_gpu_texture_resolve_desc;

typedef struct khaoz_gpu_texture_mapping {
    void* data;
    uint32_t row_pitch;
    uint32_t size_bytes;
} khaoz_gpu_texture_mapping;

typedef struct khaoz_gpu_sampler_desc {
    uint32_t size;
    uint32_t version;
    uint32_t filter;
    uint32_t address_u;
    uint32_t address_v;
    uint32_t address_w;
    uint32_t max_anisotropy;
    int32_t mip_lod_bias;
} khaoz_gpu_sampler_desc;

enum khaoz_gpu_resource_kind {
    KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER = 0,
    KHAOZ_GPU_RESOURCE_STRUCTURED_BUFFER_READ_ONLY = 1,
    KHAOZ_GPU_RESOURCE_STRUCTURED_BUFFER_READ_WRITE = 2,
    KHAOZ_GPU_RESOURCE_TEXTURE_READ_ONLY = 3,
    KHAOZ_GPU_RESOURCE_TEXTURE_READ_WRITE = 4,
    KHAOZ_GPU_RESOURCE_SAMPLER = 5
};

enum khaoz_gpu_shader_stage {
    KHAOZ_GPU_SHADER_VERTEX = 1,
    KHAOZ_GPU_SHADER_GEOMETRY = 2,
    KHAOZ_GPU_SHADER_TESSELLATION_CONTROL = 4,
    KHAOZ_GPU_SHADER_TESSELLATION_EVALUATION = 8,
    KHAOZ_GPU_SHADER_FRAGMENT = 16,
    KHAOZ_GPU_SHADER_COMPUTE = 32
};

typedef struct khaoz_gpu_shader_stage_desc {
    uint32_t size;
    uint32_t version;
    const void* spirv;
    const char* entry_point;
    uint32_t spirv_bytes;
    uint32_t entry_point_bytes; /* Byte span of the supplied stage's UTF-8 entry name, excluding its terminator. */
    uint32_t precise; /* Set to 1 when the supplied SPIR-V already declares its binary32 float-controls policy. */
} khaoz_gpu_shader_stage_desc;

typedef struct khaoz_gpu_shader_binding {
    uint32_t size;
    uint32_t version;
    uint32_t set;
    uint32_t binding;
    uint32_t kind;
} khaoz_gpu_shader_binding;

typedef struct khaoz_gpu_shader_program_desc {
    uint32_t size;
    uint32_t version;
    const khaoz_gpu_shader_stage_desc* vertex;
    const khaoz_gpu_shader_stage_desc* fragment;
    const khaoz_gpu_shader_binding* bindings;
    uint32_t binding_count;
} khaoz_gpu_shader_program_desc;

enum khaoz_gpu_shader_payload_kind { KHAOZ_GPU_SHADER_PAYLOAD_SPIRV = 1, KHAOZ_GPU_SHADER_PAYLOAD_MSL = 2 };

enum khaoz_gpu_metal_namespace {
    KHAOZ_GPU_METAL_NAMESPACE_BUFFER = 0,
    KHAOZ_GPU_METAL_NAMESPACE_TEXTURE = 1,
    KHAOZ_GPU_METAL_NAMESPACE_SAMPLER = 2
};

#define KHAOZ_GPU_SHADER_ENTRY_POINT_MAX_BYTES 255u

typedef struct khaoz_gpu_shader_payload {
    uint32_t size;
    uint32_t version;
    uint32_t stage;
    uint32_t kind;
    const void* bytes;
    const char* entry_point;
    uint32_t byte_count;
    uint32_t entry_point_bytes;
    uint32_t precise_math; /* 0 or 1. SPIR-V must already declare the requested policy. */
} khaoz_gpu_shader_payload;

typedef struct khaoz_gpu_shader_binding_v2 {
    uint32_t size;
    uint32_t version;
    uint32_t set;
    uint32_t binding;
    uint32_t kind;
    uint32_t stages;
    uint32_t metal_index;
    uint32_t metal_namespace;
} khaoz_gpu_shader_binding_v2;

typedef struct khaoz_gpu_compute_program_desc {
    uint32_t size;
    uint32_t version;
    const khaoz_gpu_shader_payload* shader;
    const khaoz_gpu_shader_binding_v2* bindings;
    uint32_t binding_count;
    uint32_t workgroup_x;
    uint32_t workgroup_y;
    uint32_t workgroup_z;
} khaoz_gpu_compute_program_desc;

typedef struct khaoz_gpu_graphics_program_desc {
    uint32_t size;
    uint32_t version;
    const khaoz_gpu_shader_payload* vertex;
    const khaoz_gpu_shader_payload* fragment;
    const khaoz_gpu_shader_binding_v2* bindings;
    uint32_t binding_count;
} khaoz_gpu_graphics_program_desc;

typedef struct khaoz_gpu_compute_pipeline_desc {
    uint32_t size;
    uint32_t version;
    khaoz_gpu_handle program;
    const khaoz_gpu_handle* layouts;
    uint32_t layout_count;
} khaoz_gpu_compute_pipeline_desc;

typedef struct khaoz_gpu_dispatch_desc {
    uint32_t size;
    uint32_t version;
    uint32_t group_count_x;
    uint32_t group_count_y;
    uint32_t group_count_z;
} khaoz_gpu_dispatch_desc;

typedef struct khaoz_gpu_resource_layout_element {
    uint32_t size;
    uint32_t version;
    uint32_t kind;
    uint32_t stages;
    uint32_t dynamic_offset;
} khaoz_gpu_resource_layout_element;

typedef struct khaoz_gpu_resource_layout_desc {
    uint32_t size;
    uint32_t version;
    const khaoz_gpu_resource_layout_element* elements;
    uint32_t element_count;
} khaoz_gpu_resource_layout_desc;

typedef struct khaoz_gpu_resource_binding {
    uint32_t size;
    uint32_t version;
    khaoz_gpu_handle resource;
    uint32_t offset;      /* Buffer byte offset. Zero for textures and samplers. */
    uint32_t range_bytes; /* Nonempty buffer byte window. Zero for textures and samplers. */
} khaoz_gpu_resource_binding;

typedef struct khaoz_gpu_resource_set_desc {
    uint32_t size;
    uint32_t version;
    khaoz_gpu_handle layout;
    const khaoz_gpu_resource_binding* bindings;
    uint32_t binding_count;
} khaoz_gpu_resource_set_desc;

enum khaoz_gpu_topology {
    KHAOZ_GPU_TOPOLOGY_TRIANGLE_LIST = 0,
    KHAOZ_GPU_TOPOLOGY_TRIANGLE_STRIP = 1,
    KHAOZ_GPU_TOPOLOGY_LINE_LIST = 2,
    KHAOZ_GPU_TOPOLOGY_LINE_STRIP = 3,
    KHAOZ_GPU_TOPOLOGY_POINT_LIST = 4
};

enum khaoz_gpu_vertex_format {
    KHAOZ_GPU_VERTEX_FORMAT_FLOAT1 = 0,
    KHAOZ_GPU_VERTEX_FORMAT_FLOAT2 = 1,
    KHAOZ_GPU_VERTEX_FORMAT_FLOAT3 = 2,
    KHAOZ_GPU_VERTEX_FORMAT_FLOAT4 = 3
};

enum khaoz_gpu_cull { KHAOZ_GPU_CULL_BACK = 0, KHAOZ_GPU_CULL_FRONT = 1, KHAOZ_GPU_CULL_NONE = 2 };

enum khaoz_gpu_fill { KHAOZ_GPU_FILL_SOLID = 0, KHAOZ_GPU_FILL_WIREFRAME = 1 };

enum khaoz_gpu_front_face { KHAOZ_GPU_FRONT_FACE_CLOCKWISE = 0, KHAOZ_GPU_FRONT_FACE_COUNTER_CLOCKWISE = 1 };

enum khaoz_gpu_compare {
    KHAOZ_GPU_COMPARE_NEVER = 0,
    KHAOZ_GPU_COMPARE_LESS = 1,
    KHAOZ_GPU_COMPARE_EQUAL = 2,
    KHAOZ_GPU_COMPARE_LESS_EQUAL = 3,
    KHAOZ_GPU_COMPARE_GREATER = 4,
    KHAOZ_GPU_COMPARE_NOT_EQUAL = 5,
    KHAOZ_GPU_COMPARE_GREATER_EQUAL = 6,
    KHAOZ_GPU_COMPARE_ALWAYS = 7
};

enum khaoz_gpu_blend_factor {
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
    KHAOZ_GPU_BLEND_FACTOR_INVERSE_CONSTANT = 11
};

enum khaoz_gpu_blend_operation {
    KHAOZ_GPU_BLEND_OPERATION_ADD = 0,
    KHAOZ_GPU_BLEND_OPERATION_SUBTRACT = 1,
    KHAOZ_GPU_BLEND_OPERATION_REVERSE_SUBTRACT = 2,
    KHAOZ_GPU_BLEND_OPERATION_MINIMUM = 3,
    KHAOZ_GPU_BLEND_OPERATION_MAXIMUM = 4
};

enum khaoz_gpu_pipeline_field {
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
    KHAOZ_GPU_PIPELINE_FIELD_PORTABILITY_ATTRIBUTE = 13
};

typedef struct khaoz_gpu_vertex_binding {
    uint32_t size;
    uint32_t version;
    uint32_t stride;
    /* Zero steps per vertex. Metal uses the given instance step rate. Vulkan admits one. */
    uint32_t per_instance;
} khaoz_gpu_vertex_binding;

typedef struct khaoz_gpu_vertex_attribute {
    uint32_t size;
    uint32_t version;
    uint32_t binding;
    uint32_t offset;
    uint32_t format;
} khaoz_gpu_vertex_attribute;

typedef struct khaoz_gpu_pipeline_attachment {
    uint32_t size;
    uint32_t version;
    uint32_t format;
    uint32_t blend_enabled;
    uint32_t source_color;
    uint32_t destination_color;
    uint32_t color_operation;
    uint32_t source_alpha;
    uint32_t destination_alpha;
    uint32_t alpha_operation;
} khaoz_gpu_pipeline_attachment;

typedef struct khaoz_gpu_graphics_pipeline_desc {
    uint32_t size;
    uint32_t version;
    khaoz_gpu_handle program;
    const khaoz_gpu_handle* layouts;
    uint32_t layout_count;
    const khaoz_gpu_vertex_binding* vertex_bindings;
    uint32_t vertex_binding_count;
    const khaoz_gpu_vertex_attribute* vertex_attributes;
    uint32_t vertex_attribute_count;
    const khaoz_gpu_pipeline_attachment* colors;
    uint32_t color_count;
    uint32_t has_depth;
    uint32_t depth_format;
    uint32_t sample_count;
    uint32_t topology;
    uint32_t cull;
    uint32_t fill;
    uint32_t front_face;
    uint32_t depth_clip;
    uint32_t depth_test;
    uint32_t depth_write;
    uint32_t depth_compare;
    float blend_constant[4];
} khaoz_gpu_graphics_pipeline_desc;

typedef struct khaoz_gpu_framebuffer_desc {
    uint32_t size;
    uint32_t version;
    const khaoz_gpu_handle* colors;
    uint32_t color_count;
    khaoz_gpu_handle depth;
} khaoz_gpu_framebuffer_desc;

#define KHAOZ_GPU_MAX_COLOR_ATTACHMENTS 64u

typedef struct khaoz_gpu_framebuffer_info {
    uint32_t size;
    uint32_t version;
    uint32_t color_count;
    uint32_t color_formats[KHAOZ_GPU_MAX_COLOR_ATTACHMENTS];
    uint32_t depth_format;
    uint32_t sample_count;
} khaoz_gpu_framebuffer_info;

typedef struct khaoz_gpu_attachment_store_desc {
    uint32_t size;
    uint32_t version;
    uint64_t discard_color_mask;
    uint32_t discard_depth;
    uint32_t discard_stencil;
} khaoz_gpu_attachment_store_desc;

typedef struct khaoz_gpu_attachment_clear_state {
    uint32_t size;
    uint32_t version;
    uint64_t consumed_batches;
    uint64_t pending_color_mask;
    uint32_t pending_depth_stencil;
    uint32_t reserved;
} khaoz_gpu_attachment_clear_state;

typedef struct khaoz_gpu_color_clear_desc {
    uint32_t size;
    uint32_t version;
    uint32_t index;
    float red;
    float green;
    float blue;
    float alpha;
} khaoz_gpu_color_clear_desc;

typedef struct khaoz_gpu_scissor_desc {
    uint32_t size;
    uint32_t version;
    uint32_t index;
    uint32_t x;
    uint32_t y;
    uint32_t width;
    uint32_t height;
} khaoz_gpu_scissor_desc;

typedef struct khaoz_gpu_draw_desc {
    uint32_t size;
    uint32_t version;
    uint32_t vertex_count;
    uint32_t instance_count;
    uint32_t first_vertex;
    uint32_t first_instance;
} khaoz_gpu_draw_desc;

enum khaoz_gpu_index_format { KHAOZ_GPU_INDEX_UINT16 = 0, KHAOZ_GPU_INDEX_UINT32 = 1 };

typedef struct khaoz_gpu_draw_indexed_desc {
    uint32_t size;
    uint32_t version;
    uint32_t index_count;
    uint32_t instance_count;
    uint32_t first_index;
    int32_t vertex_offset;
    uint32_t first_instance;
} khaoz_gpu_draw_indexed_desc;

KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_device_create(const khaoz_gpu_device_desc* desc, khaoz_gpu_handle* device,
                                                          khaoz_gpu_refusal* refusal);
/* Stage payload, entry name and binding spans are borrowed only for the call. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_compute_program_create(khaoz_gpu_handle device,
                                                                   const khaoz_gpu_compute_program_desc* desc,
                                                                   khaoz_gpu_handle* program,
                                                                   khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_graphics_program_create(khaoz_gpu_handle device,
                                                                    const khaoz_gpu_graphics_program_desc* desc,
                                                                    khaoz_gpu_handle* program,
                                                                    khaoz_gpu_refusal* refusal);
/* The layout span is in logical set order and is borrowed for the duration of the call. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_compute_pipeline_create(khaoz_gpu_handle device,
                                                                    const khaoz_gpu_compute_pipeline_desc* desc,
                                                                    khaoz_gpu_handle* pipeline,
                                                                    khaoz_gpu_refusal* refusal);
/* Compute binds never change graphics binds. A zero set token clears a compute slot. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_commands_set_compute_pipeline(khaoz_gpu_handle device,
                                                                          khaoz_gpu_handle commands,
                                                                          khaoz_gpu_handle pipeline,
                                                                          khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_commands_set_compute_resource_set(khaoz_gpu_handle device,
                                                                              khaoz_gpu_handle commands,
                                                                              khaoz_gpu_handle set, uint32_t slot,
                                                                              uint32_t dynamic_offset,
                                                                              khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_commands_dispatch(khaoz_gpu_handle device, khaoz_gpu_handle commands,
                                                              const khaoz_gpu_dispatch_desc* groups,
                                                              khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_graphics_pipeline_create(khaoz_gpu_handle device,
                                                                     const khaoz_gpu_graphics_pipeline_desc* desc,
                                                                     khaoz_gpu_handle* pipeline,
                                                                     khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_framebuffer_create(khaoz_gpu_handle device,
                                                               const khaoz_gpu_framebuffer_desc* desc,
                                                               khaoz_gpu_handle* framebuffer,
                                                               khaoz_gpu_refusal* refusal);
/* Reports the pipeline attachment shape. Unused color entries are zero and absent depth is UINT32_MAX. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_framebuffer_describe(khaoz_gpu_handle device, khaoz_gpu_handle framebuffer,
                                                                 khaoz_gpu_framebuffer_info* info,
                                                                 khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_commands_require_recording(khaoz_gpu_handle device,
                                                                       khaoz_gpu_handle commands,
                                                                       khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_commands_set_framebuffer(khaoz_gpu_handle device, khaoz_gpu_handle commands,
                                                                     khaoz_gpu_handle framebuffer,
                                                                     const khaoz_gpu_attachment_store_desc* stores,
                                                                     khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_commands_clear_color(khaoz_gpu_handle device, khaoz_gpu_handle commands,
                                                                 const khaoz_gpu_color_clear_desc* clear,
                                                                 khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_commands_clear_depth(khaoz_gpu_handle device, khaoz_gpu_handle commands,
                                                                 float depth, khaoz_gpu_refusal* refusal);
/* Read the open or sealed Metal recording without encoding work. Failures preserve state. */
KHAOZ_API khaoz_status KHAOZ_CALL
khaoz_gpu_commands_read_attachment_clear_state(khaoz_gpu_handle device, khaoz_gpu_handle commands,
                                               khaoz_gpu_attachment_clear_state* state, khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_commands_set_pipeline(khaoz_gpu_handle device, khaoz_gpu_handle commands,
                                                                  khaoz_gpu_handle pipeline,
                                                                  khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_commands_set_graphics_resource_set(khaoz_gpu_handle device,
                                                                               khaoz_gpu_handle commands,
                                                                               khaoz_gpu_handle set, uint32_t slot,
                                                                               uint32_t dynamic_offset,
                                                                               khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_commands_set_scissor(khaoz_gpu_handle device, khaoz_gpu_handle commands,
                                                                 const khaoz_gpu_scissor_desc* rect,
                                                                 khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_commands_set_full_scissor(khaoz_gpu_handle device,
                                                                      khaoz_gpu_handle commands,
                                                                      khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_commands_draw(khaoz_gpu_handle device, khaoz_gpu_handle commands,
                                                          const khaoz_gpu_draw_desc* draw, khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_commands_set_vertex_buffer(khaoz_gpu_handle device,
                                                                       khaoz_gpu_handle commands,
                                                                       khaoz_gpu_handle buffer, uint32_t slot,
                                                                       uint32_t offset, khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_commands_set_index_buffer(khaoz_gpu_handle device,
                                                                      khaoz_gpu_handle commands,
                                                                      khaoz_gpu_handle buffer, uint32_t format,
                                                                      uint32_t offset, khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_commands_draw_indexed(khaoz_gpu_handle device, khaoz_gpu_handle commands,
                                                                  const khaoz_gpu_draw_indexed_desc* draw,
                                                                  khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_device_describe(khaoz_gpu_handle device, khaoz_gpu_device_info* info,
                                                            khaoz_gpu_refusal* refusal);
/* Set size and version. Vulkan samples without a lock or driver call and preserves the output on refusal. */
/* Metal clears a correctly sized output and returns unsupported. */
/* Outstanding writes are a gauge. Duration fields are cumulative nanoseconds. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_device_read_counters(khaoz_gpu_handle device,
                                                                 khaoz_gpu_device_counters* counters,
                                                                 khaoz_gpu_refusal* refusal);
/* Initialize size and version before calling. A live device reports lost as zero. */
/* After a loss, recording and queue calls do nothing and return KHAOZ_OK. Recording still needs an open list. */
/* Uploads and submits still check their arguments. Waits report completion and fences read as signaled. */
/* Release and description still work. Fenced reads, timestamps and pipeline reads refuse with DEVICE_LOST. */
/* Vulkan refuses maps too, and every creation except a fence and a framebuffer. Metal still creates and maps. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_device_read_loss(khaoz_gpu_handle device, khaoz_gpu_device_loss* loss,
                                                             khaoz_gpu_refusal* refusal);
/* Initialize size and version before calling. This cold read takes locks. A freed resource leaves the totals once */
/* the GPU has finished with it. On Metal a texture and its staging bytes can leave them at the release. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_device_read_memory(khaoz_gpu_handle device, khaoz_gpu_device_memory* memory,
                                                               khaoz_gpu_refusal* refusal);
/* Initialize size and version before calling. Failure leaves the record untouched. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_device_describe_v2(khaoz_gpu_handle device, khaoz_gpu_device_info_v2* info,
                                                               khaoz_gpu_refusal* refusal);
/* Initialize size and version before calling. Failure leaves the record untouched. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_device_describe_v3(khaoz_gpu_handle device, khaoz_gpu_device_info_v3* info,
                                                               khaoz_gpu_refusal* refusal);
/* Initialize size and version before calling. Failure leaves the record untouched. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_device_describe_v4(khaoz_gpu_handle device, khaoz_gpu_device_info_v4* info,
                                                               khaoz_gpu_refusal* refusal);
/* Present the window frame if written, then collect completed work and recycle frame storage. */
/* The Vulkan window owner thread runs the boundary. Cocoa layer configuration applies on AppKit main. */
/* Host reentry may read presentation and diagnostics. */
/* Nested boundary and destroy calls refuse with KHAOZ_GPU_REASON_WINDOW_QUEUE_BUSY. */
/* Cocoa acquisition during a boundary with pending configuration refuses with WINDOW_FRAME_UNAVAILABLE. */
/* Vulkan raw present and the Metal Cocoa boundary reserve queue admission and give the same refusal. */
/* Bounded waits succeed with completed set to zero while the queue is reserved. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_device_frame_boundary(khaoz_gpu_handle device, khaoz_gpu_refusal* refusal);
typedef uint32_t(KHAOZ_CALL* khaoz_gpu_has_trace_arm)(void* context);
typedef const char*(KHAOZ_CALL* khaoz_gpu_take_trace_arm)(void* context);

typedef struct khaoz_gpu_trace_arm_desc {
    uint32_t size;
    uint32_t version;
    khaoz_gpu_has_trace_arm has_arm;
    khaoz_gpu_take_trace_arm take_arm;
    void* context;
} khaoz_gpu_trace_arm_desc;

/* Initialize size and version. A bad header reports DESCRIPTOR with the device token. */
/* Both callbacks are required. A missing callback reports INVALID_ARGUMENT with the device token. */
/* Cocoa Metal calls has_arm after present, outside internal locks. A zero result leaves offscreen recording open. */
/* A nonzero result allows trace start if no unsubmitted Metal buffer exists. */
/* After reserving allocation, Cocoa Metal calls take_arm outside internal locks. */
/* Return null or a null-terminated UTF-8 path valid until the boundary returns. */
/* Native command buffer allocation refuses with WINDOW_QUEUE_BUSY during trace start. */
/* A live trace stops at the first boundary after a submitted command list, without either callback. */
/* The legacy path stops it the same way. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_device_frame_boundary_with_trace(khaoz_gpu_handle device,
                                                                             const khaoz_gpu_trace_arm_desc* arm,
                                                                             khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_device_wait(khaoz_gpu_handle device, uint64_t timeout_ns,
                                                        uint32_t* completed, khaoz_gpu_refusal* refusal);
/* Waits only for submitted GPU commands before close, leaving the device open. */
/* timeout_ns is capped at the backend close budget. Zero probes without waiting. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_device_drain_for_close(khaoz_gpu_handle device, uint64_t timeout_ns,
                                                                   khaoz_gpu_refusal* refusal);
/* Metal Cocoa destroy is refused during acquisition, layer updates, present or window metric sampling. */
/* WINDOW_QUEUE_BUSY identifies the device and leaves its host lease active for an owner-thread retry. */
/* Cocoa destroy closes admission before a bounded GPU drain and retires each matched drawable. */
/* WINDOW_CLOSE_INCONCLUSIVE keeps the device and its Cocoa lease live for another AppKit main-thread destroy. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_device_destroy(khaoz_gpu_handle device, khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_buffer_create(khaoz_gpu_handle device, const khaoz_gpu_buffer_desc* desc,
                                                          khaoz_gpu_handle* buffer, khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_commands_create(khaoz_gpu_handle device, khaoz_gpu_handle* commands,
                                                            khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_fence_create(khaoz_gpu_handle device, khaoz_gpu_handle* fence,
                                                         khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_resource_destroy(khaoz_gpu_handle device, khaoz_gpu_handle resource,
                                                             khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_commands_begin(khaoz_gpu_handle device, khaoz_gpu_handle commands,
                                                           khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_commands_end(khaoz_gpu_handle device, khaoz_gpu_handle commands,
                                                         khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_commands_update_buffer(khaoz_gpu_handle device, khaoz_gpu_handle commands,
                                                                   khaoz_gpu_handle buffer, uint32_t offset,
                                                                   const void* data, uint32_t length,
                                                                   khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_commands_copy_buffer(khaoz_gpu_handle device, khaoz_gpu_handle commands,
                                                                 khaoz_gpu_handle source, uint32_t source_offset,
                                                                 khaoz_gpu_handle target, uint32_t target_offset,
                                                                 uint32_t length, khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_submit(khaoz_gpu_handle device, khaoz_gpu_handle commands,
                                                   const khaoz_gpu_handle* fences, uint32_t fence_count,
                                                   khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_fence_signaled(khaoz_gpu_handle device, khaoz_gpu_handle fence,
                                                           uint32_t* signaled, khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_fence_reset(khaoz_gpu_handle device, khaoz_gpu_handle fence,
                                                        khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_buffer_update(khaoz_gpu_handle device, khaoz_gpu_handle buffer,
                                                          uint32_t offset, const void* data, uint32_t length,
                                                          khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_buffer_map(khaoz_gpu_handle device, khaoz_gpu_handle buffer, uint32_t mode,
                                                       void** data, khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_buffer_unmap(khaoz_gpu_handle device, khaoz_gpu_handle buffer,
                                                         khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_buffer_try_read(khaoz_gpu_handle device, khaoz_gpu_handle buffer,
                                                            khaoz_gpu_handle fence, uint32_t offset, void* data,
                                                            uint32_t length, uint32_t* completed,
                                                            khaoz_gpu_refusal* refusal);

KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_texture_create(khaoz_gpu_handle device, const khaoz_gpu_texture_desc* desc,
                                                           khaoz_gpu_handle* texture, khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_texture_update(khaoz_gpu_handle device, khaoz_gpu_handle texture,
                                                           const khaoz_gpu_texture_region* region, const void* data,
                                                           uint32_t length, khaoz_gpu_refusal* refusal);
/* Resolve color mip zero and layer zero on both textures during active recording. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_commands_resolve_texture(khaoz_gpu_handle device, khaoz_gpu_handle commands,
                                                                     const khaoz_gpu_texture_resolve_desc* request,
                                                                     khaoz_gpu_refusal* refusal);
/* A null copy region copies the entire texture. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_commands_copy_texture(khaoz_gpu_handle device, khaoz_gpu_handle commands,
                                                                  khaoz_gpu_handle source, khaoz_gpu_handle target,
                                                                  const khaoz_gpu_texture_copy_desc* region,
                                                                  khaoz_gpu_refusal* refusal);
/* Generates the non-base levels of the supported sampled mip profile using linear blits. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_commands_generate_mipmaps(khaoz_gpu_handle device,
                                                                      khaoz_gpu_handle commands,
                                                                      khaoz_gpu_handle texture,
                                                                      khaoz_gpu_refusal* refusal);
/* A zero fence flushes setup, then drains for read modes or waits for the texture's last use for write mode. */
/* A fenced read returns null while completion is pending. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_texture_try_map(khaoz_gpu_handle device, khaoz_gpu_handle texture,
                                                            khaoz_gpu_handle fence, uint32_t mode,
                                                            khaoz_gpu_texture_mapping* mapping,
                                                            khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_texture_unmap(khaoz_gpu_handle device, khaoz_gpu_handle texture,
                                                          khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_sampler_create(khaoz_gpu_handle device, const khaoz_gpu_sampler_desc* desc,
                                                           khaoz_gpu_handle* sampler, khaoz_gpu_refusal* refusal);

/* Descriptors and their contents are borrowed through the call. Entry point length excludes any terminator. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_shader_program_create(khaoz_gpu_handle device,
                                                                  const khaoz_gpu_shader_program_desc* desc,
                                                                  khaoz_gpu_handle* program,
                                                                  khaoz_gpu_refusal* refusal);

/* Layout elements and resources are matched by position. All input spans are borrowed through the call. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_resource_layout_create(khaoz_gpu_handle device,
                                                                   const khaoz_gpu_resource_layout_desc* desc,
                                                                   khaoz_gpu_handle* layout,
                                                                   khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_resource_set_create(khaoz_gpu_handle device,
                                                                const khaoz_gpu_resource_set_desc* desc,
                                                                khaoz_gpu_handle* set, khaoz_gpu_refusal* refusal);

enum khaoz_gpu_backend { KHAOZ_GPU_BACKEND_VULKAN = 0, KHAOZ_GPU_BACKEND_METAL = 1 };

enum khaoz_gpu_diagnostic_feature {
    KHAOZ_GPU_DIAGNOSTIC_COMPILER_METADATA = 1,
    KHAOZ_GPU_DIAGNOSTIC_RUNTIME_INVOCATIONS = 2,
    /* Metal-only. An explicit device exposes counter metadata only if COMPILER_METADATA is also set. */
    KHAOZ_GPU_DIAGNOSTIC_METAL_EXPLICIT_SETTINGS = 4
};

typedef struct khaoz_gpu_device_diagnostic_desc {
    uint32_t size;
    uint32_t version;
    khaoz_gpu_device_desc legacy;
    uint32_t backend;
    uint32_t diagnostic_features;
    /* Zero selects the default of three frames. Otherwise the range is two to sixteen. */
    uint32_t frames_in_flight;
} khaoz_gpu_device_diagnostic_desc;

enum khaoz_gpu_window_kind {
    KHAOZ_GPU_WINDOW_WIN32 = 1,
    KHAOZ_GPU_WINDOW_XLIB = 2,
    KHAOZ_GPU_WINDOW_WAYLAND = 3,
    KHAOZ_GPU_WINDOW_COCOA = 4,
    KHAOZ_GPU_WINDOW_PLATFORM = 5
};

enum khaoz_gpu_window_flag {
    KHAOZ_GPU_WINDOW_VSYNC = 1,
    KHAOZ_GPU_WINDOW_DRAWABLE_AVAILABLE = 2,
    /* A successful admission releases all resources before returning and leaves the device output zero. */
    KHAOZ_GPU_WINDOW_ADMISSION_ONLY = 4
};

enum khaoz_gpu_window_adapter_failure {
    KHAOZ_GPU_WINDOW_ADAPTER_SWAPCHAIN = 1,
    KHAOZ_GPU_WINDOW_ADAPTER_PRESENT_QUEUE = 2,
    KHAOZ_GPU_WINDOW_ADAPTER_SURFACE_PROFILE = 4,
    /* Reserved with KHAOZ_GPU_REASON_WINDOW_PRESENT_COMPLETION. */
    KHAOZ_GPU_WINDOW_ADAPTER_PRESENT_COMPLETION = 8
};

/* Window and display_or_module hold HWND/HINSTANCE, XID/Display, surface/display, Cocoa/zero or platform token/zero. */
typedef struct khaoz_gpu_borrowed_window_desc {
    uint32_t size;
    uint32_t version;
    uint32_t kind;
    uint32_t reserved;
    uint64_t window;
    uint64_t display_or_module;
} khaoz_gpu_borrowed_window_desc;

typedef struct khaoz_gpu_device_windowed_desc {
    uint32_t size;
    uint32_t version;
    uint32_t width;
    uint32_t height;
    uint32_t flags;
    uint32_t reserved;
    khaoz_gpu_borrowed_window_desc window;
    khaoz_gpu_device_diagnostic_desc startup;
} khaoz_gpu_device_windowed_desc;

enum khaoz_gpu_presentation_flag {
    KHAOZ_GPU_PRESENTATION_VSYNC = 1,
    KHAOZ_GPU_PRESENTATION_DRAWABLE = 2,
    KHAOZ_GPU_PRESENTATION_CAPTURE_SUPPORTED = 4,
    /* The current drawable can be read as a copy source. */
    KHAOZ_GPU_PRESENTATION_CAPTURE_ENABLED = 8,
    KHAOZ_GPU_PRESENTATION_RECREATE_PENDING = 16,
    KHAOZ_GPU_PRESENTATION_SURFACE_LOST = 32,
    KHAOZ_GPU_PRESENTATION_CAPTURE_REQUESTED = 64
};

enum khaoz_gpu_presentation_field {
    KHAOZ_GPU_PRESENTATION_FIELD_EXTENT = 1,
    KHAOZ_GPU_PRESENTATION_FIELD_VSYNC = 2,
    KHAOZ_GPU_PRESENTATION_FIELD_CAPTURE = 4
};

typedef struct khaoz_gpu_presentation_config {
    uint32_t size;
    uint32_t version;
    uint32_t fields;
    uint32_t width;
    uint32_t height;
    uint32_t vsync;
    uint32_t capture;
} khaoz_gpu_presentation_config;

/* framebuffer is borrowed. format is a khaoz_gpu_pixel_format. A zero framebuffer signals no presentation. */
typedef struct khaoz_gpu_presentation_snapshot {
    uint32_t size;
    uint32_t version;
    khaoz_gpu_handle framebuffer;
    uint64_t generation;
    uint64_t sequence;
    uint64_t acquisitions;
    uint64_t image_submissions;
    uint64_t presents;
    uint32_t width;
    uint32_t height;
    uint32_t format;
    uint32_t flags;
    int32_t driver_result;
    uint32_t reserved;
} khaoz_gpu_presentation_snapshot;

enum khaoz_gpu_window_instance_feature {
    KHAOZ_GPU_WINDOW_INSTANCE_SURFACE = 1,
    KHAOZ_GPU_WINDOW_INSTANCE_WIN32 = 2,
    KHAOZ_GPU_WINDOW_INSTANCE_XLIB = 4,
    KHAOZ_GPU_WINDOW_INSTANCE_WAYLAND = 8,
    KHAOZ_GPU_WINDOW_INSTANCE_SYNC_VALIDATION = 16
};

/* A window that presents on Vulkan reports exactly one of the last three, the route that retires its presents. */
enum khaoz_gpu_window_device_feature {
    KHAOZ_GPU_WINDOW_DEVICE_SWAPCHAIN = 1,
    KHAOZ_GPU_WINDOW_DEVICE_DYNAMIC_RENDERING = 2,
    KHAOZ_GPU_WINDOW_DEVICE_SYNCHRONIZATION_2 = 4,
    KHAOZ_GPU_WINDOW_DEVICE_TIMELINE_SEMAPHORE = 8,
    KHAOZ_GPU_WINDOW_DEVICE_KHR_PRESENT_FENCE = 16,
    KHAOZ_GPU_WINDOW_DEVICE_EXT_PRESENT_FENCE = 32,
    KHAOZ_GPU_WINDOW_DEVICE_PRESENT_QUEUE_IDLE = 64
};

#define KHAOZ_GPU_PRESENTATION_MODE_CAPACITY 8

typedef struct khaoz_gpu_presentation_snapshot_v2 {
    khaoz_gpu_presentation_snapshot legacy;
    /* Vulkan queue-present calls or Metal present-buffer commits. */
    uint64_t present_attempts;
    /* Vulkan VkResult. Metal scheduling has no synchronous result and leaves this zero. */
    int32_t present_result;
    uint32_t graphics_queue_family;
    uint32_t present_queue_family;
    uint32_t driver_id;
    uint32_t api_version;
    uint32_t present_mode;
    uint8_t driver_uuid[16];
    uint32_t instance_api_version;
    uint32_t instance_features;
    uint32_t device_features;
    /* Full surface mode count. A count above capacity means the returned prefix is incomplete. */
    uint32_t supported_mode_count;
    uint32_t supported_modes[KHAOZ_GPU_PRESENTATION_MODE_CAPACITY];
} khaoz_gpu_presentation_snapshot_v2;

typedef struct khaoz_gpu_timestamp_pool_desc {
    uint32_t size;
    uint32_t version;
    uint32_t capacity;
} khaoz_gpu_timestamp_pool_desc;

enum khaoz_gpu_timestamp_operation {
    KHAOZ_GPU_TIMESTAMP_BEGIN = 0,
    KHAOZ_GPU_TIMESTAMP_WRITE = 1,
    KHAOZ_GPU_TIMESTAMP_END = 2,
    KHAOZ_GPU_TIMESTAMP_ARM_FINAL = 3
};

typedef struct khaoz_gpu_timestamp_command_desc {
    uint32_t size;
    uint32_t version;
    khaoz_gpu_handle pool;
    uint32_t operation;
    /* Count for begin, index for write and arm, zero for end. */
    uint32_t value;
} khaoz_gpu_timestamp_command_desc;

typedef struct khaoz_gpu_timestamp_resolve_desc {
    uint32_t size;
    uint32_t version;
    khaoz_gpu_handle fence;
    uint64_t* ticks;
    uint32_t tick_capacity;
} khaoz_gpu_timestamp_resolve_desc;

enum khaoz_gpu_timestamp_status {
    KHAOZ_GPU_TIMESTAMP_PENDING = 0,
    KHAOZ_GPU_TIMESTAMP_READY = 1,
    KHAOZ_GPU_TIMESTAMP_INVALID = 2
};

typedef struct khaoz_gpu_timestamp_resolve_result {
    uint32_t size;
    uint32_t version;
    uint32_t status;
    uint32_t written_ticks;
    /* IEEE binary64 nanoseconds per tick, zero unless Ready. */
    uint64_t period_bits;
} khaoz_gpu_timestamp_resolve_result;

enum khaoz_gpu_diagnostic_read_kind {
    KHAOZ_GPU_DIAGNOSTIC_CONSTRUCTION_IDENTITY = 0,
    KHAOZ_GPU_DIAGNOSTIC_PIPELINE_METADATA = 1
};

enum khaoz_gpu_diagnostic_status {
    KHAOZ_GPU_DIAGNOSTIC_AVAILABLE = 0,
    KHAOZ_GPU_DIAGNOSTIC_UNSUPPORTED = 1,
    KHAOZ_GPU_DIAGNOSTIC_INVALID = 2
};

enum khaoz_gpu_diagnostic_reason {
    KHAOZ_GPU_DIAGNOSTIC_NONE = 0,
    KHAOZ_GPU_DIAGNOSTIC_BACKEND_UNAVAILABLE = 1,
    KHAOZ_GPU_DIAGNOSTIC_NOT_REQUESTED = 2,
    KHAOZ_GPU_DIAGNOSTIC_DEVICE_UNSUPPORTED = 3,
    KHAOZ_GPU_DIAGNOSTIC_CAPTURE_MISSING = 4,
    KHAOZ_GPU_DIAGNOSTIC_QUERY_FAILED = 5,
    KHAOZ_GPU_DIAGNOSTIC_LIMIT_EXCEEDED = 6
};

enum khaoz_gpu_diagnostic_budget_field {
    KHAOZ_GPU_DIAGNOSTIC_BUDGET_BYTES = 0,
    KHAOZ_GPU_DIAGNOSTIC_BUDGET_EXECUTABLES = 1,
    KHAOZ_GPU_DIAGNOSTIC_BUDGET_STATISTICS_PER_EXECUTABLE = 2,
    KHAOZ_GPU_DIAGNOSTIC_BUDGET_TOTAL_STATISTICS = 3,
    KHAOZ_GPU_DIAGNOSTIC_BUDGET_TEXT_BYTES = 4,
    KHAOZ_GPU_DIAGNOSTIC_BUDGET_COMPILER_FLAGS_BYTES = 5,
    KHAOZ_GPU_DIAGNOSTIC_BUDGET_ENUMERATION_ATTEMPTS = 6
};

#define KHAOZ_GPU_DIAGNOSTIC_MAX_BYTES 1048576u

typedef struct khaoz_gpu_diagnostic_read_desc {
    uint32_t size;
    uint32_t version;
    uint32_t kind;
    uint32_t byte_capacity;
    uint8_t* bytes;
    uint32_t max_executables;
    uint32_t max_statistics_per_executable;
    uint32_t max_total_statistics;
    uint32_t max_text_utf8_bytes;
    uint32_t max_compiler_flags_utf8_bytes;
    uint32_t max_enumeration_attempts;
} khaoz_gpu_diagnostic_read_desc;

typedef struct khaoz_gpu_diagnostic_read_result {
    uint32_t size;
    uint32_t version;
    uint32_t status;
    uint32_t reason;
    uint32_t written_bytes;
    uint32_t required_bytes;
} khaoz_gpu_diagnostic_read_result;

enum khaoz_gpu_compiler_count_flag {
    KHAOZ_GPU_COMPILER_EXECUTABLE_COUNT = 1,
    KHAOZ_GPU_COMPILER_EXECUTABLE_COUNT_COMPLETE = 2,
    KHAOZ_GPU_COMPILER_TOTAL_STATISTICS = 4,
    KHAOZ_GPU_COMPILER_REFUSED_EXECUTABLE_INDEX = 8,
    KHAOZ_GPU_COMPILER_REFUSED_COUNT = 16
};

typedef struct khaoz_gpu_compiler_read_counts {
    uint32_t size;
    uint32_t version;
    uint32_t flags;
    uint32_t executable_count;
    uint64_t total_statistics;
    uint32_t refused_executable_index;
    uint32_t refused_count;
} khaoz_gpu_compiler_read_counts;

typedef struct khaoz_gpu_device_diagnostic_info {
    uint32_t size;
    uint32_t version;
    uint32_t driver_version;
    uint32_t capture_flags;
    uint8_t adapter_id[16];
} khaoz_gpu_device_diagnostic_info;

/* The vendor, device and UUID are the ones the driver writes into its own pipeline cache header. */
typedef struct khaoz_gpu_pipeline_cache_info {
    uint32_t size;
    uint32_t version;
    uint32_t vendor_id;
    uint32_t device_id;
    uint32_t driver_version;
    uint32_t reserved;
    uint8_t cache_uuid[16];
    /* Zero until a seed or a first pipeline creates the cache. */
    uint64_t required_bytes;
    /* Zero unless the whole cache fits the caller's bytes. */
    uint64_t written_bytes;
} khaoz_gpu_pipeline_cache_info;

typedef struct khaoz_gpu_pipeline_witness_desc {
    uint32_t size;
    uint32_t version;
    const uint8_t* json;
    uint32_t json_bytes;
} khaoz_gpu_pipeline_witness_desc;

/* Validate both headers. Diagnostic requests are frozen before opening the selected backend. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_device_create_v2(const khaoz_gpu_device_diagnostic_desc* request,
                                                             khaoz_gpu_handle* device, khaoz_gpu_refusal* refusal);
/* The v2 legacy header takes the enclosing size. Absent queues and present mode are UINT32_MAX. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_device_read_presentation(khaoz_gpu_handle device,
                                                                     khaoz_gpu_presentation_snapshot* snapshot,
                                                                     khaoz_gpu_refusal* refusal);
/* Publishes the requested fields for the next boundary. Either zero extent axis marks drawable unavailable. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_device_configure_presentation(khaoz_gpu_handle device,
                                                                          const khaoz_gpu_presentation_config* request,
                                                                          khaoz_gpu_refusal* refusal);
/* Records the held frame bound by the open list into mip zero and layer zero of a matching texture. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_commands_copy_swapchain_color(khaoz_gpu_handle device,
                                                                          khaoz_gpu_handle commands,
                                                                          khaoz_gpu_handle destination,
                                                                          khaoz_gpu_refusal* refusal);
/* Call on the window owner thread and keep the borrowed handles live through device destruction. */
/* Cocoa Metal requires an NSWindow on the AppKit main thread. A native open returns a device with exclusive custody. */
/* WINDOW_ADMISSION_ONLY checks reversible attachment, returns the lease and writes a zero device token. */
/* Reserve raw Cocoa handles for hosts that allow GPU attachment. Platform-owned windows use the platform tag. */
/* A platform token leases its window through definitive close. Any failed open returns the lease. */
/* The live window replaces the width, height and DRAWABLE_AVAILABLE of a platform request. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_device_create_windowed(const khaoz_gpu_device_windowed_desc* request,
                                                                   khaoz_gpu_handle* device,
                                                                   khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_timestamp_pool_create(khaoz_gpu_handle device,
                                                                  const khaoz_gpu_timestamp_pool_desc* request,
                                                                  khaoz_gpu_handle* pool, khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_commands_timestamps(khaoz_gpu_handle device, khaoz_gpu_handle commands,
                                                                const khaoz_gpu_timestamp_command_desc* request,
                                                                khaoz_gpu_refusal* refusal);
/* Initialize both headers. Pending and Invalid leave ticks untouched. This call never waits. */
/* The fence belongs to the submission that ended the batch and stays live and unreset through resolution. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_timestamp_try_resolve(khaoz_gpu_handle device, khaoz_gpu_handle pool,
                                                                  const khaoz_gpu_timestamp_resolve_desc* request,
                                                                  khaoz_gpu_timestamp_resolve_result* result,
                                                                  khaoz_gpu_refusal* refusal);
/* Cold read into a bounded UTF-8 JSON span. Initialize both headers. */
/* Zero byte capacity permits refusal or a size probe without materializing evidence. */
/* Available denotes a published snapshot. A complete compiler report with no statistics can itself be Unsupported. */
/* Metal metadata uses schema "khaoz.metal.hardware-metadata/1". Vulkan metadata uses the compiler report schema. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_pipeline_read_diagnostics(khaoz_gpu_handle device,
                                                                      khaoz_gpu_handle pipeline,
                                                                      const khaoz_gpu_diagnostic_read_desc* request,
                                                                      khaoz_gpu_diagnostic_read_result* result,
                                                                      khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_device_describe_diagnostics(khaoz_gpu_handle device,
                                                                        khaoz_gpu_device_diagnostic_info* info,
                                                                        khaoz_gpu_refusal* refusal);
/* Vulkan only. Seed once, before the first pipeline. A driver refusal reports PIPELINE_CACHE_SEED. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_device_seed_pipeline_cache(khaoz_gpu_handle device, const uint8_t* bytes,
                                                                       uint64_t byte_count, khaoz_gpu_refusal* refusal);
/* Vulkan only. Zero byte capacity reads the identity and the size. A lost device refuses. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_device_read_pipeline_cache(khaoz_gpu_handle device, uint8_t* bytes,
                                                                       uint64_t byte_capacity,
                                                                       khaoz_gpu_pipeline_cache_info* info,
                                                                       khaoz_gpu_refusal* refusal);
/* Vulkan and Metal require and copy the caller's compact UTF-8 JSON witness. Limit: 32 KiB and eight value levels. */
/* CompilerFlags is limited to 16,384 decoded UTF-8 bytes. Vulkan requires literal flags. Metal accepts JSON escapes. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_graphics_pipeline_create_v2(khaoz_gpu_handle device,
                                                                        const khaoz_gpu_graphics_pipeline_desc* desc,
                                                                        const khaoz_gpu_pipeline_witness_desc* witness,
                                                                        khaoz_gpu_handle* pipeline,
                                                                        khaoz_gpu_refusal* refusal);
/* Budgeted compiler read. Initialize all three headers and select PIPELINE_METADATA. */
/* Each backend uses the schema of its raw pipeline metadata read. */
/* Vulkan can publish a partial report and counts before a device-loss refusal. */
/* Vulkan's Available snapshot can contain an Invalid report. */
/* Metal publishes complete hardware metadata and counts together. A refused enumeration leaves bytes untouched. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_pipeline_read_budgeted_diagnostics(
    khaoz_gpu_handle device, khaoz_gpu_handle pipeline, const khaoz_gpu_diagnostic_read_desc* request,
    khaoz_gpu_diagnostic_read_result* result, khaoz_gpu_compiler_read_counts* counts, khaoz_gpu_refusal* refusal);

#ifdef __cplusplus
}
#endif

#endif
