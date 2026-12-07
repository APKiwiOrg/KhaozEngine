#ifndef KHAOZ_RENDER_H
#define KHAOZ_RENDER_H

#include "khaoz_core.h"
#include "khaoz_gpu.h"

#ifdef __cplusplus
extern "C" {
#endif

#define KHAOZ_RENDER_DESCRIPTOR_VERSION 1u
#define KHAOZ_RENDER_PACKET_VERSION 1u
#define KHAOZ_RENDER_PACKET_ALIGNMENT 8u
#define KHAOZ_RENDER_PACKET_NO_BLOCK 0xffffffffu
#define KHAOZ_RENDER_NO_PROGRAM_INDEX 0xffffffffu

typedef uint64_t khaoz_renderer_token;
typedef uint64_t khaoz_render_resource_token;

enum khaoz_render_reason {
    KHAOZ_RENDER_REASON_NONE = 0,
    KHAOZ_RENDER_REASON_DESCRIPTOR_SIZE = 1,
    KHAOZ_RENDER_REASON_DESCRIPTOR_VERSION = 2,
    KHAOZ_RENDER_REASON_DEVICE_STALE = 3,
    KHAOZ_RENDER_REASON_DEVICE_KIND = 4,
    KHAOZ_RENDER_REASON_RENDERER_STALE = 5,
    KHAOZ_RENDER_REASON_RENDERER_KIND = 6,
    KHAOZ_RENDER_REASON_WRONG_THREAD = 7,
    KHAOZ_RENDER_REASON_DEVICE_UNAVAILABLE = 9,
    KHAOZ_RENDER_REASON_OUTPUT_REQUIRED = 10,
    KHAOZ_RENDER_REASON_PACKET_BUFFER = 11,
    KHAOZ_RENDER_REASON_PACKET_ALIGNMENT = 12,
    KHAOZ_RENDER_REASON_PACKET_VERSION = 13,
    KHAOZ_RENDER_REASON_PACKET_HEADER_SIZE = 14,
    KHAOZ_RENDER_REASON_PACKET_TOTAL_SIZE = 15,
    KHAOZ_RENDER_REASON_PACKET_TABLE_BOUNDS = 16,
    KHAOZ_RENDER_REASON_BLOCK_KIND = 17,
    KHAOZ_RENDER_REASON_BLOCK_ALIGNMENT = 18,
    KHAOZ_RENDER_REASON_BLOCK_BOUNDS = 19,
    KHAOZ_RENDER_REASON_BLOCK_STRIDE = 20,
    KHAOZ_RENDER_REASON_BLOCK_SIZE = 21,
    KHAOZ_RENDER_REASON_BLOCK_COUNT = 22,
    KHAOZ_RENDER_REASON_BLOCK_DUPLICATE = 23,
    KHAOZ_RENDER_REASON_BLOCK_OVERLAP = 24,
    KHAOZ_RENDER_REASON_BLOCK_MISSING = 25,
    KHAOZ_RENDER_REASON_FEATURE_UNPORTED = 26,
    KHAOZ_RENDER_REASON_PROGRAM_MALFORMED = 27,
    KHAOZ_RENDER_REASON_PROGRAM_DUPLICATE = 28,
    KHAOZ_RENDER_REASON_PROGRAM_UNKNOWN = 29,
    KHAOZ_RENDER_REASON_PROGRAM_CREATION = 30,
    KHAOZ_RENDER_REASON_RESOURCE_RETIREMENT = 31,
    KHAOZ_RENDER_REASON_DESCRIPTOR_BACKEND = 32,
    KHAOZ_RENDER_REASON_PROGRAM_BACKEND_MISMATCH = 33,
    KHAOZ_RENDER_REASON_PROGRAM_HOST_ALLOCATION = 34
};

enum khaoz_render_feature {
    KHAOZ_RENDER_FEATURE_FRAME_RECORDING = 1,
    KHAOZ_RENDER_FEATURE_RIGID_DRAWS = 2,
    KHAOZ_RENDER_FEATURE_BACKGROUND = 3,
    KHAOZ_RENDER_FEATURE_POST_CHAIN = 4
};

enum khaoz_render_block_kind {
    KHAOZ_RENDER_BLOCK_FRAME_VIEW = 1,
    KHAOZ_RENDER_BLOCK_RIGID_INSTANCES = 2,
    KHAOZ_RENDER_BLOCK_POST_SETTINGS = 3,
    KHAOZ_RENDER_BLOCK_SHADOW_SETTINGS = 4,
    KHAOZ_RENDER_BLOCK_QUALITY_SETTINGS = 5,
    KHAOZ_RENDER_BLOCK_ENVIRONMENT_SETTINGS = 6,
    KHAOZ_RENDER_BLOCK_DEBUG_SETTINGS = 7,
    KHAOZ_RENDER_BLOCK_TRANSITION_SETTINGS = 8
};

enum khaoz_render_rigid_flags {
    KHAOZ_RENDER_RIGID_ANCHORED = 1u << 0u,
    KHAOZ_RENDER_RIGID_CASTS_SHADOWS = 1u << 1u,
    KHAOZ_RENDER_RIGID_SHADOW_ONLY = 1u << 2u,
    KHAOZ_RENDER_RIGID_INVERT_SHADOW_DISSOLVE = 1u << 3u,
    KHAOZ_RENDER_RIGID_DYNAMIC_SHADOW = 1u << 4u,
    KHAOZ_RENDER_RIGID_CUT_INSIDE_INTERIORS = 1u << 5u
};

typedef struct khaoz_render_renderer_desc {
    uint32_t size;
    uint32_t version;
    khaoz_gpu_handle device;
    uint32_t backend; /* The khaoz_gpu_backend used by the provider that created the device. */
} khaoz_render_renderer_desc;

/* Little-endian and IEEE 754 binary32. The block table starts immediately after the header. */
typedef struct khaoz_render_packet_header {
    uint32_t version;
    uint32_t header_size;
    uint32_t total_size;
    uint32_t block_count;
} khaoz_render_packet_header;

/* Offsets count bytes from the packet base. A revision is the producer's change counter. */
typedef struct khaoz_render_packet_block {
    uint32_t kind;
    uint32_t offset;
    uint32_t size;
    uint32_t count;
    uint32_t stride;
    uint32_t revision;
} khaoz_render_packet_block;

/* Matrices use System.Numerics row order, before jitter and GPU clip correction. View and view_projection */
/* are render-relative. Camera position is absolute. Jitter is internal pixels (right and down) or clip */
/* translation. Viewport is in display-target pixels and camera_cut is 0 or 1. */
typedef struct khaoz_render_frame_view {
    int64_t frame_index;
    float absolute_view_projection[16];
    float view[16];
    float projection[16];
    float view_projection[16];
    float render_origin[3];
    float jitter_pixels[2];
    float jitter_clip[2];
    float camera_position[3];
    int32_t viewport_x;
    int32_t viewport_y;
    int32_t viewport_width;
    int32_t viewport_height;
    int32_t internal_width;
    int32_t internal_height;
    int32_t display_width;
    int32_t display_height;
    uint32_t camera_cut;
    float effect_time_seconds;
} khaoz_render_frame_view;

/* Transform is absolute unless ANCHORED is set, when it is local to the three signed world coordinates. */
/* Transform has System.Numerics row order. Tint, emissive and dissolve_edge_color have RGBA order. */
typedef struct khaoz_render_rigid_instance {
    uint64_t mesh_token;
    uint64_t motion_key;
    int64_t anchor_x;
    int64_t anchor_y;
    int64_t anchor_z;
    float transform[16];
    float tint[4];
    float emissive[4];
    float dissolve_edge_color[4];
    float specular;
    float shininess;
    float dissolve;
    float dissolve_edge_width;
    float dissolve_complement;
    uint32_t flags;
} khaoz_render_rigid_instance;

typedef struct khaoz_render_prepare_results {
    uint64_t packet_digest;
    uint32_t block_count;
    uint32_t rigid_instance_count;
} khaoz_render_prepare_results;

typedef struct khaoz_render_record_results {
    uint32_t recorded_pass_count;
    uint32_t recorded_draw_count;
} khaoz_render_record_results;

enum khaoz_render_program_options { KHAOZ_RENDER_PROGRAM_EAGER = 1u };

/* UTF-8 byte spans without terminators. The id must be nonempty. An empty variant names the default. */
typedef struct khaoz_render_program_key {
    const char* id;
    const char* variant;
    uint32_t id_bytes;
    uint32_t variant_bytes;
} khaoz_render_program_key;

/* Graphics records supply vertex and fragment with zero workgroup dimensions. */
/* Compute records supply only compute with three nonzero workgroup dimensions. */
typedef struct khaoz_render_program_record {
    khaoz_render_program_key key;
    const khaoz_gpu_shader_payload* vertex;
    const khaoz_gpu_shader_payload* fragment;
    const khaoz_gpu_shader_payload* compute;
    const khaoz_gpu_shader_binding_v2* bindings;
    uint32_t binding_count;
    uint32_t workgroup_x;
    uint32_t workgroup_y;
    uint32_t workgroup_z;
} khaoz_render_program_record;

/* payload_kind identifies the GPU device's shader format for this table. */
typedef struct khaoz_render_program_table {
    uint32_t size;
    uint32_t version;
    const khaoz_render_program_record* programs;
    uint32_t program_count;
    uint32_t payload_kind;
    uint32_t options;
} khaoz_render_program_table;

/* Descriptor refusals report the supplied size, version or backend in descriptor_value. */
/* Device refusals set device and the renderer if available. Renderer token refusals set renderer. */
/* Wrong-thread refusals set both. RESOURCE_RETIREMENT sets both and the GPU reason in descriptor_value. */
/* FEATURE_UNPORTED sets feature, device and renderer. Packet refusals set renderer, block_kind (0 if */
/* inapplicable), and a zero-based block_index (PACKET_NO_BLOCK if there is no offending table entry). */
/* Expected and actual values for packet refusals: */
/* BUFFER: minimum header bytes and supplied bytes (0 for a null pointer). */
/* PACKET_ALIGNMENT: required alignment and base address remainder. */
/* VERSION and HEADER_SIZE: supported version or header size and declared value. */
/* TOTAL_SIZE: supplied byte count and declared byte count. */
/* TABLE_BOUNDS: table end and supplied byte count. */
/* KIND: 0 and the unsupported block kind. */
/* BLOCK_ALIGNMENT: required alignment and block offset. */
/* BOUNDS: table end and block start if the start is too early, otherwise packet size and block end. */
/* STRIDE: record size and declared stride. */
/* SIZE: count times stride and declared block size. */
/* COUNT and MISSING: required count and actual count. */
/* DUPLICATE and OVERLAP: the earlier and offending block indices. */
typedef struct khaoz_render_refusal {
    uint32_t reason;
    uint32_t descriptor_value;
    khaoz_gpu_handle device;
    khaoz_renderer_token renderer;
    uint32_t block_index;
    uint32_t block_kind;
    uint64_t expected;
    uint64_t actual;
    uint32_t feature;
    uint32_t reserved;
} khaoz_render_refusal;

/* Render refusal identifies the owner. A GPU creation failure sets gpu_status and gpu_refusal. */
/* PROGRAM_BACKEND_MISMATCH sets expected and actual shader payload kinds and NO_PROGRAM_INDEX. */
/* PROGRAM_HOST_ALLOCATION identifies the program without setting GPU fields. */
typedef struct khaoz_render_program_refusal {
    khaoz_render_refusal render;
    khaoz_render_program_key program_key;
    uint32_t program_index;
    int32_t gpu_status;
    khaoz_gpu_refusal gpu_refusal;
} khaoz_render_program_refusal;

/* Success supplies a renderer-owned token. Failure supplies a refusal for this input row. */
typedef struct khaoz_render_program_result {
    khaoz_render_resource_token program;
    khaoz_render_program_refusal refusal;
} khaoz_render_program_result;

/* Renderer use requires a live GPU device. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_render_renderer_create(const khaoz_render_renderer_desc* desc,
                                                               khaoz_renderer_token* renderer,
                                                               khaoz_render_refusal* refusal);

/* The creating thread can destroy the renderer after device teardown. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_render_renderer_destroy(khaoz_renderer_token renderer,
                                                                khaoz_render_refusal* refusal);

/* Register atomically with respect to malformed or duplicate records. All input spans are copied. */
/* EAGER requires an output slot per record and attempts every program. Creation failures, including host */
/* allocation, are reported in their rows. Refusal keys borrow the corresponding input key spans. */
/* Without EAGER, results must be NULL and result_count zero. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_render_programs_register(khaoz_renderer_token renderer,
                                                                 const khaoz_render_program_table* table,
                                                                 khaoz_render_program_result* results,
                                                                 uint32_t result_count,
                                                                 khaoz_render_program_refusal* refusal);

/* Resolve creates the shader on first use and returns the same renderer-owned token on later calls. */
/* A program refusal borrows key spans for identification and sets program_index to NO_PROGRAM_INDEX. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_render_program_resolve(khaoz_renderer_token renderer,
                                                               const khaoz_render_program_key* key,
                                                               khaoz_render_resource_token* program,
                                                               khaoz_render_program_refusal* refusal);

/* The packet and each block start must satisfy PACKET_ALIGNMENT. Version 1 requires one frame view and */
/* permits one rigid stream, including an empty stream. The settings kinds are reserved. Metadata is checked */
/* before reading payloads. The caller keeps the bytes unchanged and readable for this call only. */
/* The digest is FNV-1a over each block payload's size bytes in table order, including record padding. */
/* Start at 14695981039346656037, XOR each unsigned byte, then multiply by 1099511628211 modulo 2^64. */
/* Header, table, gaps and trailing bytes are excluded. Results are zeroed on refusal. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_render_prepare(khaoz_renderer_token renderer, const void* packet,
                                                       uint32_t packet_size, khaoz_render_prepare_results* results,
                                                       khaoz_render_refusal* refusal);

/* The host retains its command list and target. This implementation refuses frame recording before */
/* using either token. Results are zeroed on refusal. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_render_record(khaoz_renderer_token renderer, khaoz_gpu_handle host_command_list,
                                                      khaoz_gpu_handle host_target,
                                                      khaoz_render_record_results* results,
                                                      khaoz_render_refusal* refusal);

#ifdef __cplusplus
}
#endif

#endif
