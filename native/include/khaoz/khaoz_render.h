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
#define KHAOZ_RENDER_MAX_HOST_COLORS 8u
#define KHAOZ_RENDER_NO_DEPTH 0xffffffffu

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
    KHAOZ_RENDER_REASON_PROGRAM_HOST_ALLOCATION = 34,
    KHAOZ_RENDER_REASON_PACKED_IMAGE_KIND = 35,
    KHAOZ_RENDER_REASON_PACKED_IMAGE_CAPACITY = 36,
    KHAOZ_RENDER_REASON_FRAME_NOT_PREPARED = 37,
    KHAOZ_RENDER_REASON_HOST_OUTPUT_DESCRIPTION = 38,
    KHAOZ_RENDER_REASON_RECORD_GPU_FAILURE = 39,
    KHAOZ_RENDER_REASON_RECORDED_DIAGNOSTICS_KIND = 40,
    KHAOZ_RENDER_REASON_RECORDED_DIAGNOSTICS_CAPACITY = 41,
    KHAOZ_RENDER_REASON_FRAME_NOT_RECORDED = 42,
    KHAOZ_RENDER_REASON_SHADOW_LAYOUT = 43,
    KHAOZ_RENDER_REASON_ENVIRONMENT_DISC_COUNT = 44,
    KHAOZ_RENDER_REASON_ENVIRONMENT_FOG_TAP_COUNT = 45,
    /* descriptor_value is the skinned row. expected is MAX_SKIN_BONES, or the live mesh's bone count. */
    KHAOZ_RENDER_REASON_SKIN_BONE_COUNT = 46,
    /* descriptor_value is the skinned row. expected is the palette's matrix count, actual the row's range end. */
    KHAOZ_RENDER_REASON_SKIN_BONE_RANGE = 47,
    /* Record refuses a skin the CPU would deform when a weighted vertex needs a bone past MAX_SKIN_BONES. */
    /* descriptor_value is that vertex of its mesh. expected is MAX_SKIN_BONES, actual the mesh's caller key. */
    KHAOZ_RENDER_REASON_SKIN_BONE_INDEX = 48,
    KHAOZ_RENDER_REASON_WATER_DISC_COUNT = 49,
    KHAOZ_RENDER_REASON_WATER_ROW = 50,
    KHAOZ_RENDER_REASON_WATER_LEVEL_COUNT = 51,
    /* Descriptor_value is the outline group, expected the part count of the packet and actual the end of its range. */
    KHAOZ_RENDER_REASON_OUTLINE_PART_RANGE = 52,
    /* Descriptor_value is a skinned outline part. In block_kind OUTLINE_PARTS its bone count is refused, as in */
    /* SKIN_BONE_COUNT, and in OUTLINE_BONES its range, as in SKIN_BONE_RANGE. */
    KHAOZ_RENDER_REASON_OUTLINE_PART_BONES = 53,
    /* descriptor_value is the row with the invalid blend. expected is the largest supported blend. */
    KHAOZ_RENDER_REASON_EFFECT_BLEND = 80,
    /* descriptor_value is the style row. expected is the sample count, actual is the range end. */
    KHAOZ_RENDER_REASON_TRAIL_SAMPLE_RANGE = 81,
    /* descriptor_value is the style row. expected and actual are minimum and supplied samples, */
    /* or remaining capacity and requested segments when the total is too large. */
    KHAOZ_RENDER_REASON_TRAIL_SEGMENT_COUNT = 82,
    /* descriptor_value is the billboard row. expected and actual are minimum and supplied texture keys. */
    KHAOZ_RENDER_REASON_EFFECT_TEXTURE_KEY = 83,
    /* descriptor_value is the particle row. expected is the violated grid bound, actual the dimension. */
    KHAOZ_RENDER_REASON_PARTICLE_GRID = 84,
    /* descriptor_value is the particle row. expected is the largest allowed key, actual the supplied key. */
    KHAOZ_RENDER_REASON_PARTICLE_TEXTURE_KEY = 85,
    /* Descriptor_value is the foliage row in each of these. expected is the slot count of the packet. */
    KHAOZ_RENDER_REASON_FOLIAGE_SLOT = 98,
    /* expected is the patch count of the row's live batch. */
    KHAOZ_RENDER_REASON_FOLIAGE_PATCH = 99,
    /* A row draws at least one instance. expected is what the patch holds, or one for a row that asks for none. */
    KHAOZ_RENDER_REASON_FOLIAGE_COUNT = 100,
    /* A casting row names a patch that casts none. expected is KHAOZ_ASSETS_FOLIAGE_CASTS_SHADOWS, actual its flags. */
    KHAOZ_RENDER_REASON_FOLIAGE_CASTER = 101,
    /* A row says otherwise than its live batch whether the plants stand at an anchor. expected and actual are the */
    /* ANCHORED flag of the batch and of the row. */
    KHAOZ_RENDER_REASON_FOLIAGE_ANCHOR = 102
};

enum khaoz_render_feature {
    KHAOZ_RENDER_FEATURE_RESERVED_1 = 1,
    KHAOZ_RENDER_FEATURE_SKY = 2,
    KHAOZ_RENDER_FEATURE_ATMOSPHERE = 3,
    KHAOZ_RENDER_FEATURE_LDR = 4,
    KHAOZ_RENDER_FEATURE_BLOOM = 5,
    KHAOZ_RENDER_FEATURE_COLOR_GRADE = 6,
    KHAOZ_RENDER_FEATURE_QUANTIZATION = 7,
    KHAOZ_RENDER_FEATURE_DITHER = 8,
    KHAOZ_RENDER_FEATURE_FXAA = 9,
    KHAOZ_RENDER_FEATURE_TEMPORAL = 10,
    KHAOZ_RENDER_FEATURE_AMBIENT_OCCLUSION = 11,
    KHAOZ_RENDER_FEATURE_MSAA = 12,
    KHAOZ_RENDER_FEATURE_SUPERSAMPLING = 13,
    KHAOZ_RENDER_FEATURE_KEY_SHADOW_MAP = 14,
    KHAOZ_RENDER_FEATURE_BLOB_SHADOWS = 15,
    KHAOZ_RENDER_FEATURE_POINT_LIGHTS = 16,
    KHAOZ_RENDER_FEATURE_POINT_SHADOWS = 17,
    KHAOZ_RENDER_FEATURE_GROUND_DECALS = 18,
    KHAOZ_RENDER_FEATURE_WATER = 19,
    KHAOZ_RENDER_FEATURE_PARTICLES = 20,
    KHAOZ_RENDER_FEATURE_DISTORTION = 21,
    KHAOZ_RENDER_FEATURE_DISPLAY_BILLBOARDS = 22,
    KHAOZ_RENDER_FEATURE_TEXTURED_BILLBOARDS = 23,
    KHAOZ_RENDER_FEATURE_BEAMS = 24,
    KHAOZ_RENDER_FEATURE_TRAILS = 25,
    KHAOZ_RENDER_FEATURE_OVERLAY_MESHES = 26,
    KHAOZ_RENDER_FEATURE_SILHOUETTES = 27,
    KHAOZ_RENDER_FEATURE_TARGET_OUTLINES = 28,
    KHAOZ_RENDER_FEATURE_DISPLAY_FILLS = 29,
    KHAOZ_RENDER_FEATURE_DEPTH_LINES = 30,
    KHAOZ_RENDER_FEATURE_TRANSITION = 31,
    KHAOZ_RENDER_FEATURE_INTERIOR_CUT = 32,
    KHAOZ_RENDER_FEATURE_DEBUG_VIEW = 33,
    KHAOZ_RENDER_FEATURE_SKINNING = 34,
    KHAOZ_RENDER_FEATURE_COVERAGE = 35,
    KHAOZ_RENDER_FEATURE_FOLIAGE = 36,
    KHAOZ_RENDER_FEATURE_SPLAT = 37,
    KHAOZ_RENDER_FEATURE_TILE_GROUND = 38,
    KHAOZ_RENDER_FEATURE_TERRAIN = 39,
    KHAOZ_RENDER_FEATURE_MATERIAL_MAPS = 40,
    KHAOZ_RENDER_FEATURE_DISSOLVE = 41,
    KHAOZ_RENDER_FEATURE_DIRECTIONAL_INDIRECT = 42,
    KHAOZ_RENDER_FEATURE_MIP_DOWNSAMPLE = 43,
    KHAOZ_RENDER_FEATURE_LIT_VISIBILITY = 44,
    KHAOZ_RENDER_FEATURE_TEXTURE = 45,
    KHAOZ_RENDER_FEATURE_PROP = 46,
    KHAOZ_RENDER_FEATURE_PROGRESSIVE_UPLOAD = 47
};

enum khaoz_render_block_kind {
    KHAOZ_RENDER_BLOCK_FRAME_VIEW = 1,
    KHAOZ_RENDER_BLOCK_RIGID_INSTANCES = 2,
    KHAOZ_RENDER_BLOCK_POST_SETTINGS = 3,
    KHAOZ_RENDER_BLOCK_SHADOW_SETTINGS = 4,
    KHAOZ_RENDER_BLOCK_QUALITY_SETTINGS = 5,
    KHAOZ_RENDER_BLOCK_ENVIRONMENT_SETTINGS = 6,
    KHAOZ_RENDER_BLOCK_DEBUG_SETTINGS = 7,
    KHAOZ_RENDER_BLOCK_TRANSITION_SETTINGS = 8,
    KHAOZ_RENDER_BLOCK_REQUIRED_FEATURES = 9,
    KHAOZ_RENDER_BLOCK_DISPLAY_LINES = 10, /* khaoz_render_line_vertex pairs, drawn unjittered on the host. */
    KHAOZ_RENDER_BLOCK_SHADOW_CAPTURE = 11,
    KHAOZ_RENDER_BLOCK_POINT_LIGHTS = 12,
    KHAOZ_RENDER_BLOCK_POINT_CLUSTER_VIEW = 13,
    KHAOZ_RENDER_BLOCK_PALETTE = 14,
    KHAOZ_RENDER_BLOCK_POINT_SHADOW_SETTINGS = 15,
    KHAOZ_RENDER_BLOCK_DISTORTION_SPRITES = 16,
    KHAOZ_RENDER_BLOCK_DISTORTION_SETTINGS = 17,
    KHAOZ_RENDER_BLOCK_TEMPORAL_SETTINGS = 18,
    KHAOZ_RENDER_BLOCK_PREVIOUS_RIGID = 19,
    KHAOZ_RENDER_BLOCK_SHADOW_BLOBS = 20,
    KHAOZ_RENDER_BLOCK_GROUND_DECALS = 21,
    KHAOZ_RENDER_BLOCK_DECAL_SETTINGS = 22,
    KHAOZ_RENDER_BLOCK_AMBIENT_OCCLUSION = 23,
    KHAOZ_RENDER_BLOCK_TEMPORAL_RESOLVE_SETTINGS = 24,
    KHAOZ_RENDER_BLOCK_SKINNED_INSTANCES = 25,
    KHAOZ_RENDER_BLOCK_BONE_PALETTE = 26,
    KHAOZ_RENDER_BLOCK_SKINNING_SETTINGS = 27,
    KHAOZ_RENDER_BLOCK_WATER_SETTINGS = 28,
    KHAOZ_RENDER_BLOCK_WATER_LOOKS = 29,
    KHAOZ_RENDER_BLOCK_WATER_PLANES = 30,
    KHAOZ_RENDER_BLOCK_WATER_FOCUS_AXES = 31,
    KHAOZ_RENDER_BLOCK_PREVIOUS_SKINS = 32,
    KHAOZ_RENDER_BLOCK_PREVIOUS_BONES = 33,
    KHAOZ_RENDER_BLOCK_WATER_BATHYMETRY = 34,
    KHAOZ_RENDER_BLOCK_WATER_OPTICS = 35,
    KHAOZ_RENDER_BLOCK_WATER_CAUSTIC_VIEW = 36,
    KHAOZ_RENDER_BLOCK_SILHOUETTES = 37,
    KHAOZ_RENDER_BLOCK_OUTLINE_GROUPS = 38,
    KHAOZ_RENDER_BLOCK_OUTLINE_PARTS = 39,
    KHAOZ_RENDER_BLOCK_DISPLAY_FILLS = 40, /* khaoz_render_line_vertex triples, drawn unjittered on the host. */
    KHAOZ_RENDER_BLOCK_DEPTH_LINES = 41,   /* khaoz_render_line_vertex pairs, drawn with the jitter of the scene. */
    KHAOZ_RENDER_BLOCK_EFFECT_SETTINGS = 42,
    KHAOZ_RENDER_BLOCK_DISPLAY_BILLBOARDS = 43,
    KHAOZ_RENDER_BLOCK_BEAMS = 44,
    KHAOZ_RENDER_BLOCK_TRAIL_STYLES = 45,
    KHAOZ_RENDER_BLOCK_TRAIL_SAMPLES = 46,
    KHAOZ_RENDER_BLOCK_OVERLAY_MESHES = 47,
    KHAOZ_RENDER_BLOCK_TEXTURED_BILLBOARDS = 48,
    KHAOZ_RENDER_BLOCK_PARTICLES = 49,
    KHAOZ_RENDER_BLOCK_OUTLINE_BONES = 60,
    KHAOZ_RENDER_BLOCK_WATER_SURFACES = 61,
    KHAOZ_RENDER_BLOCK_INTERIOR_CUT = 62,
    KHAOZ_RENDER_BLOCK_FOLIAGE_UNIFORMS = 70,
    KHAOZ_RENDER_BLOCK_FOLIAGE_DRAWS = 71,
    KHAOZ_RENDER_BLOCK_FOLIAGE_CASTERS = 72
};

enum khaoz_render_rigid_flags {
    KHAOZ_RENDER_RIGID_ANCHORED = 1u << 0u,
    KHAOZ_RENDER_RIGID_CASTS_SHADOWS = 1u << 1u,
    KHAOZ_RENDER_RIGID_SHADOW_ONLY = 1u << 2u,
    KHAOZ_RENDER_RIGID_INVERT_SHADOW_DISSOLVE = 1u << 3u,
    KHAOZ_RENDER_RIGID_DYNAMIC_SHADOW = 1u << 4u,
    KHAOZ_RENDER_RIGID_CUT_INSIDE_INTERIORS = 1u << 5u,
    /* Retains the key's first-seen run position and omits this row from the upload. */
    KHAOZ_RENDER_RIGID_EARLY_CULLED = 1u << 6u,
    /* Keeps the upload row and omits it from main-pass draws. */
    KHAOZ_RENDER_RIGID_MAIN_PASS_CULLED = 1u << 7u,
    /* A key submitted while motion was off can still read history. Omit this bit in wholly inactive frames. */
    KHAOZ_RENDER_RIGID_SKIP_MOTION_WRITE = 1u << 8u
};

enum khaoz_render_shadow_mode {
    KHAOZ_RENDER_SHADOW_OFF = 0,
    KHAOZ_RENDER_SHADOW_BLOB = 1,
    KHAOZ_RENDER_SHADOW_MAP = 2
};

#define KHAOZ_RENDER_MAX_CASCADES 4u

typedef struct khaoz_render_shadow_settings {
    uint32_t requested_mode;
    uint32_t effective_mode;
    uint32_t resolution;
    uint32_t cascade_count;
    uint32_t cascade_culling;
    int32_t cull_merge_gap;
    uint32_t terrain_casts_shadows; /* Lets splat ground cast, also for point lights without a shadow mode. */
    uint32_t fused_transforms;
    float near_distance;
    float max_distance;
    float strength;
    float normal_offset;
    float constant_bias;
    float slope_bias;
    float blend;
    float hold_texels;
    float hold_caster_height;
    float camera_forward[3];
    float blob_color[4];
    float blob_opacity;
    float blob_edge_softness;
    float blob_fade_height;
    float blob_ground_y_tolerance;
    float blob_ground_max_step;
    uint32_t has_inverse_view_projection;
    float inverse_view_projection[16];
    float light_direction[3]; /* Normalized ray direction with fallback, using the capture light when present. */
    float light_rotation[16];
    float inverse_light_rotation[16];
    uint32_t reserved;
    float
        cascade_split_depths[KHAOZ_RENDER_MAX_CASCADES * KHAOZ_RENDER_MAX_CASCADES]; /* Row count - 1, count entries. */
    float light_hold_angle; /* Radians from the last recorded held direction to the submitted live direction. */
    uint32_t reserved_math;
} khaoz_render_shadow_settings;

/* Centers and caster volumes are absolute. Only count rows are present. */
typedef struct khaoz_render_shadow_capture {
    uint32_t count;
    float centers_and_radii[KHAOZ_RENDER_MAX_CASCADES * 4];
    float caster_mins[KHAOZ_RENDER_MAX_CASCADES * 3];
    float caster_maxes[KHAOZ_RENDER_MAX_CASCADES * 3];
    uint32_t reserved;
} khaoz_render_shadow_capture;

typedef struct khaoz_render_shadow_layout {
    uint32_t resolution;
    uint32_t cascade_count;
} khaoz_render_shadow_layout;

/* Casting foliage has no flag of its own. RENDERED is set while it casts, and in the first view without it. */
enum khaoz_render_shadow_pass_flags {
    KHAOZ_RENDER_SHADOW_RENDERED = 1u << 0u,
    KHAOZ_RENDER_SHADOW_HAD_PREVIOUS = 1u << 1u,
    KHAOZ_RENDER_SHADOW_RESOLUTION_CHANGED = 1u << 2u,
    KHAOZ_RENDER_SHADOW_LIGHT_MATRIX_CHANGED = 1u << 3u,
    KHAOZ_RENDER_SHADOW_CASTER_DATA_CHANGED = 1u << 4u, /* Of the rigid casters. */
    KHAOZ_RENDER_SHADOW_ANY_SKINNED_CASTER = 1u << 5u,
    KHAOZ_RENDER_SHADOW_SKINNED_CASTERS_CLEARED = 1u << 6u /* The atlas still holds skins and this view casts none. */
};

typedef struct khaoz_render_shadow_diagnostics {
    uint32_t flags;
    uint32_t cascade_count;
    uint32_t caster_candidates;
    uint32_t rigid_draw_calls;
    int32_t rigid_span_counts[KHAOZ_RENDER_MAX_CASCADES];
    int32_t cascade_caster_counts[KHAOZ_RENDER_MAX_CASCADES];
    float held_light_direction[3];
    uint32_t has_held_light;
    uint32_t skinned_caster_count; /* Kept skins that cast, whichever map sees them. */
    uint32_t skinned_draw_calls;   /* One for each of them in each cascade. */
} khaoz_render_shadow_diagnostics;

enum khaoz_render_point_light_flags { KHAOZ_RENDER_POINT_LIGHT_ANCHORED = 1u << 0u };

enum khaoz_render_point_shadow_mode {
    KHAOZ_RENDER_POINT_SHADOW_NONE = 0,
    KHAOZ_RENDER_POINT_SHADOW_STATIC = 1,
    KHAOZ_RENDER_POINT_SHADOW_DYNAMIC = 2
};

/* Position and exclusion corners are absolute, or local to the signed integer anchor when flagged. */
typedef struct khaoz_render_point_light {
    float position_radius[4];
    float color_intensity[4];
    int64_t anchor_x;
    int64_t anchor_y;
    int64_t anchor_z;
    int64_t shadow_key;
    float exclusion_min[3];
    float exclusion_max[3];
    float near_radius;
    uint32_t flags;
    uint32_t shadow_mode;
    uint32_t reserved;
} khaoz_render_point_light;

#define KHAOZ_RENDER_POINT_CLUSTER_INTERIOR_SPLITS 23u

/* Inverse of the backend-corrected raster view-projection. An absent inverse selects complete-list fallback. */
typedef struct khaoz_render_point_cluster_view {
    float inverse_raster_view_projection[16];
    float camera_forward[3];
    uint32_t has_inverse;
    uint32_t fused_transforms;
    uint32_t reserved;
    float perspective_log_range;
    float perspective_split_depths[KHAOZ_RENDER_POINT_CLUSTER_INTERIOR_SPLITS];
} khaoz_render_point_cluster_view;

typedef struct khaoz_render_point_shadow_settings {
    uint32_t enabled;
    uint32_t face_resolution;
    uint32_t row_floor;
    uint32_t static_budget;
    uint32_t dynamic_budget;
    uint32_t filter;
    float bias;
    float slope_bias;
    float light_size;
    float max_penumbra;
    float projection_scale; /* Managed square perspective scale for a 90 degree field of view. */
    uint32_t reserved;
} khaoz_render_point_shadow_settings;

enum khaoz_render_point_shadow_failure {
    KHAOZ_RENDER_POINT_SHADOW_NO_FAILURE = 0,
    KHAOZ_RENDER_POINT_SHADOW_STATIC_CAPACITY = 1,
    KHAOZ_RENDER_POINT_SHADOW_BASE_ATLAS = 2,
    KHAOZ_RENDER_POINT_SHADOW_FACE_PIPELINE = 3,
    KHAOZ_RENDER_POINT_SHADOW_FACE_BUFFER = 4,
    KHAOZ_RENDER_POINT_SHADOW_FACE_SET = 5,
    KHAOZ_RENDER_POINT_SHADOW_BASE_BINDING = 6,
    KHAOZ_RENDER_POINT_SHADOW_TRANSIENT_ATLAS = 7,
    KHAOZ_RENDER_POINT_SHADOW_TRANSIENT_BINDING = 8,
    KHAOZ_RENDER_POINT_SHADOW_DEFAULT_BINDING = 9,
    KHAOZ_RENDER_POINT_SHADOW_TRANSIENT_FACES = 10,
    KHAOZ_RENDER_POINT_SHADOW_FRAME_FACES = 11
};

typedef struct khaoz_render_point_shadow_layout {
    uint32_t face_resolution;
    uint32_t base_rows;
    uint32_t transient_rows;
    uint32_t failure;
    uint32_t requested_face_resolution;
    uint32_t requested_rows;
    uint32_t static_requests;
    uint32_t log_refusal;
} khaoz_render_point_shadow_layout;

typedef struct khaoz_render_point_shadow_diagnostics {
    uint32_t shadowed_lights;
    uint32_t static_rebuilds;
    uint32_t dynamic_renders;
    uint32_t transient_demand;
    uint32_t transient_rows_rendered;
    uint32_t transient_rigid_draws;
    uint32_t rigid_fallback_rows;
    uint32_t rigid_transition_rows;
    uint32_t face_draws; /* Rigid and skinned. */
    uint32_t slots_in_use;
    /* Skinned face draws into dynamic rows, into transient rows, and into static rows that got no transient one. */
    uint32_t dynamic_skinned_draws;
    uint32_t transient_skinned_draws;
    uint32_t fallback_skinned_draws;
    uint32_t reserved;
} khaoz_render_point_shadow_diagnostics;

enum khaoz_render_point_cluster_projection {
    KHAOZ_RENDER_POINT_CLUSTER_INVALID = 0,
    KHAOZ_RENDER_POINT_CLUSTER_ORTHOGRAPHIC = 1,
    KHAOZ_RENDER_POINT_CLUSTER_PERSPECTIVE = 2
};

typedef struct khaoz_render_point_cluster_diagnostics {
    uint32_t submitted_light_count;
    uint32_t cluster_count;
    uint32_t light_reference_count;
    uint32_t overflowed_cluster_count;
    uint32_t projection;
    float near_depth;
    float far_depth;
} khaoz_render_point_cluster_diagnostics;

enum khaoz_render_renderer_flags {
    /* Keeps a copy of what the last record uploaded, for the diagnostic kinds that name this flag. Without it those */
    /* kinds have no payload and a record allocates nothing for its diagnostics. */
    KHAOZ_RENDER_RENDERER_KEEPS_UPLOADS = 1u << 0u
};

typedef struct khaoz_render_renderer_desc {
    uint32_t size;
    uint32_t version;
    khaoz_gpu_handle device;
    uint32_t backend; /* The khaoz_gpu_backend used by the provider that created the device. */
    uint32_t host_color_count;
    uint32_t host_color_formats[KHAOZ_RENDER_MAX_HOST_COLORS]; /* Ordered khaoz_gpu_pixel_format values. */
    uint32_t host_depth_format;                                /* khaoz_gpu_pixel_format or KHAOZ_RENDER_NO_DEPTH. */
    uint32_t host_sample_count;
    uint32_t flags; /* KHAOZ_RENDER_RENDERER_KEEPS_UPLOADS or zero. */
    uint32_t reserved;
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
/* The caller's renderer-independent mesh key has slot index in bits 31..0 and generation in bits 63..32. */
/* A stale key keeps its upload row unless early-culled. It skips drawing without refusing the frame. */
typedef struct khaoz_render_rigid_instance {
    uint64_t mesh_key;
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

#define KHAOZ_RENDER_MAX_SKIN_BONES 128u

/* One skinned draw, with the rigid row's key, matrix, color and dissolve conventions. Transform is always absolute. */
/* The mesh brings its material and alpha cutoff. A stale key skips the draw without refusing the frame. */
/* Flags take the CASTS_SHADOWS, SHADOW_ONLY, INVERT_SHADOW_DISSOLVE, MAIN_PASS_CULLED and SKIP_MOTION_WRITE rigid */
/* bits. The row owns bone_count palette matrices from first_bone, as many as its mesh has bones. */
typedef struct khaoz_render_skinned_instance {
    uint64_t mesh_key;
    uint64_t motion_key;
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
    uint32_t first_bone;
    uint32_t bone_count;
} khaoz_render_skinned_instance;

/* A bone's inverse bind matrix times its posed joint, in System.Numerics row order. */
typedef struct khaoz_render_bone_matrix {
    float matrix[16];
} khaoz_render_bone_matrix;

typedef struct khaoz_render_skinning_settings {
    uint32_t cpu_skinning; /* 0 deforms in the vertex shader. 1 deforms before upload. */
    uint32_t fused_transforms;
} khaoz_render_skinning_settings;

/* World positions are absolute. Shape and orientation use the Render3D sprite enum values. */
typedef struct khaoz_render_distortion_sprite {
    float position[3];
    float size;
    uint32_t shape;
    float shape_param;
    float life_norm;
    float seed;
    float strength;
    float rotation;
    uint32_t orientation;
    float soft_fade_scale;
} khaoz_render_distortion_sprite;

/* Invert the uncorrected display matrix. Full uses divisor 2 and Reduced uses 4. */
typedef struct khaoz_render_distortion_settings {
    float inverse_view_projection[16];
    float camera_right[3];
    float camera_up[3];
    float soft_fade;
    uint32_t divisor;
} khaoz_render_distortion_settings;

/* The position is absolute and its Y is unused. Rows draw only when effective_mode is KHAOZ_RENDER_SHADOW_BLOB. */
typedef struct khaoz_render_shadow_blob {
    float position[3];
    float ground_y;
    float radius;
    float strength;
    float height_above_ground;
    uint32_t reserved;
} khaoz_render_shadow_blob;

enum khaoz_render_decal_shape {
    KHAOZ_RENDER_DECAL_CIRCLE = 0,
    KHAOZ_RENDER_DECAL_RING = 1,
    KHAOZ_RENDER_DECAL_BEAM = 2,
    KHAOZ_RENDER_DECAL_CONE = 3,
    KHAOZ_RENDER_DECAL_ARC = 4
};

enum khaoz_render_decal_blend { KHAOZ_RENDER_DECAL_ALPHA = 0, KHAOZ_RENDER_DECAL_ADDITIVE = 1 };

enum khaoz_render_decal_pattern {
    KHAOZ_RENDER_DECAL_SOLID = 0,
    KHAOZ_RENDER_DECAL_SCROLLING_NOISE = 1,
    KHAOZ_RENDER_DECAL_RADIAL_NOISE = 2,
    KHAOZ_RENDER_DECAL_MOLTEN_CRACKS = 3
};

/* The centre is absolute. Size follows the Render3D GroundDecal contract for each shape. Colours are RGBA. */
typedef struct khaoz_render_ground_decal {
    float center[3];
    float rotation;
    float size[4];
    float fill_color[4];
    float outline_color[4];
    float accent_color[4];
    int32_t shape;
    int32_t blend;
    int32_t pattern;
    uint32_t void_fallback;
    float edge_thickness;
    float fill_fraction;
    float flash_add;
    float y_tolerance;
    float max_step;
    float feather_width;
    float pattern_speed;
    float pattern_scale;
    float pattern_param;
    float interior_dim;
    float rim_glow;
    float sweep_glow;
    float sparkle;
    float runner;
    float base_fill;
    float edge_erosion;
    float void_dim;
    uint32_t reserved;
} khaoz_render_ground_decal;

enum khaoz_render_decal_quality { KHAOZ_RENDER_DECAL_FULL = 1, KHAOZ_RENDER_DECAL_REDUCED = 2 };

/* Shared by blob and ground decals. Invert the jittered raster view-projection before GPU clip correction. */
typedef struct khaoz_render_decal_settings {
    float inverse_view_projection[16];
    uint32_t quality;
    uint32_t fused_transforms;
} khaoz_render_decal_settings;

/* Present only when the device can serve the request. Zero strength asks for nothing. The inverse is of the jittered */
/* projection. Without one the opaque pass keeps its extra attachment and neither ambient occlusion draw runs. */
typedef struct khaoz_render_ambient_occlusion {
    float inverse_projection[16];
    float radius;
    float strength;
    uint32_t has_inverse_projection;
    uint32_t reserved;
} khaoz_render_ambient_occlusion;

enum khaoz_render_transition_style { KHAOZ_RENDER_TRANSITION_SOLID = 0, KHAOZ_RENDER_TRANSITION_FROZEN_CROSSFADE = 1 };

/* Increment reset_generation when clearing a transition between two active records. */
typedef struct khaoz_render_transition_settings {
    uint32_t active;
    uint32_t style;
    float cover;
    uint32_t reset_generation;
    float color[4];
} khaoz_render_transition_settings;

enum khaoz_render_post_flags {
    KHAOZ_RENDER_POST_HDR = 1u << 0u,
    KHAOZ_RENDER_POST_OUTLINE = 1u << 1u,
    KHAOZ_RENDER_POST_DISTANCE_FADE = 1u << 2u,
    KHAOZ_RENDER_POST_TRANSPARENT = 1u << 3u,
    KHAOZ_RENDER_POST_BLOOM = 1u << 4u,
    KHAOZ_RENDER_POST_QUANTIZE = 1u << 5u,
    KHAOZ_RENDER_POST_DITHER = 1u << 6u
};

enum khaoz_render_background {
    KHAOZ_RENDER_BACKGROUND_SOLID = 0,
    KHAOZ_RENDER_BACKGROUND_STARFIELD = 1,
    KHAOZ_RENDER_BACKGROUND_SKY = 2,
    KHAOZ_RENDER_BACKGROUND_ATMOSPHERE = 3
};

enum khaoz_render_scale {
    KHAOZ_RENDER_SCALE_FIXED_INTERNAL = 0,
    KHAOZ_RENDER_SCALE_MATCH_VIEWPORT = 1,
    KHAOZ_RENDER_SCALE_TEMPORAL = 2
};

enum khaoz_render_indirect_mode { KHAOZ_RENDER_INDIRECT_UNIFORM = 0, KHAOZ_RENDER_INDIRECT_DIRECTIONAL = 1 };

#define KHAOZ_RENDER_MAX_PALETTE_ENTRIES 64u
#define KHAOZ_RENDER_BLOOM_WEIGHT_COUNT 9u

typedef struct khaoz_render_palette_entry {
    float rgba[4];
} khaoz_render_palette_entry;

/* Directions are normalized by the producer with System.Numerics before writing. Colours are RGBA. */
typedef struct khaoz_render_post_settings {
    float key_direction[3];
    float fill_direction[3];
    float key_color[4];
    float fill_color[4];
    float ambient_color[4];
    float clear_color[4];
    float outline_color[4];
    float exposure;
    float chroma_preservation;
    float outline_depth_threshold;
    float outline_normal_threshold;
    float outline_fade_start;
    float outline_fade_end;
    uint32_t flags;
    int32_t tone_operator;
    int32_t cel_bands;
    uint32_t indirect_mode;
    uint32_t background;
    float grade_strength;
    uint64_t grade_look_key; /* Caller key. Missing or stale selects ordinary tonemap. */
    float bloom_threshold;
    float bloom_knee;
    float bloom_intensity;
    uint32_t bloom_radius;
    float bloom_weights[KHAOZ_RENDER_BLOOM_WEIGHT_COUNT]; /* Managed Gaussian taps from the centre outward. */
    uint32_t reserved;
} khaoz_render_post_settings;

#define KHAOZ_RENDER_MAX_SKY_DISCS 8u
#define KHAOZ_RENDER_MAX_FOG_SHADOW_SAMPLES 16u
#define KHAOZ_RENDER_IRRADIANCE_COEFFICIENTS 9u

enum khaoz_render_environment_flags {
    KHAOZ_RENDER_ENVIRONMENT_SKY = 1u << 0u,
    KHAOZ_RENDER_ENVIRONMENT_ATMOSPHERE = 1u << 1u,
    KHAOZ_RENDER_ENVIRONMENT_STYLIZED_ANCHOR = 1u << 2u,
    KHAOZ_RENDER_ENVIRONMENT_WORLD_HORIZON = 1u << 3u,
    KHAOZ_RENDER_ENVIRONMENT_PRIMARY_DISC = 1u << 4u,
    KHAOZ_RENDER_ENVIRONMENT_OPPOSITE_PRIMARY = 1u << 5u,
    KHAOZ_RENDER_ENVIRONMENT_FUSED_TRANSFORMS = 1u << 6u
};

enum khaoz_render_atmosphere_key {
    KHAOZ_RENDER_ATMOSPHERE_KEY_NONE = 0,
    KHAOZ_RENDER_ATMOSPHERE_KEY_SUN = 1,
    KHAOZ_RENDER_ATMOSPHERE_KEY_MOON = 2
};

/* Raw direction and radius, RGBA, and halo strength and falloff. */
typedef struct khaoz_render_sky_disc {
    float direction[3];
    float radius;
    float color[4];
    float halo_strength;
    float halo_falloff;
} khaoz_render_sky_disc;

typedef struct khaoz_render_atmosphere_settings {
    float planet_radius_km;
    float atmosphere_height_km;
    float world_units_per_km;
    float aerial_distance_scale;
    float rayleigh[4]; /* RGB per km, scale height. */
    float mie[4];      /* Scattering, extinction, scale height, anisotropy. */
    float ozone[4];    /* RGB per km, centre height. */
    float ground_albedo;
    float haze_density;
    float haze_scale_height;
    float ozone_width;
    float sun_illuminance;
    float sun_radius;
    float floors[4]; /* Ambient scale, fill scale, night ambient floor, night sky floor. */
    float night_tint[3];
    float aerial_onset_distance;
    uint32_t aerial_shadow_samples;
} khaoz_render_atmosphere_settings;

/* The producer evaluates CPU atmosphere transport and the celestial frame with its managed math. */
typedef struct khaoz_render_atmosphere_sample {
    float camera_height_km;
    float sun_direction[3];
    float moon_direction[3];
    float moon_fraction;
    float tint[3];
    uint32_t key_source;
    float sun_elevation_degrees;
    float moon_elevation_degrees;
    float key_visibility;
    float sun_transmission[4];  /* RGB and disc opacity. */
    float moon_transmission[4]; /* RGB and disc opacity. */
    float fog_scattering[4];    /* Rayleigh RGB and Mie. */
    float fog_multiple_scattering[3];
    float fog_horizon[2]; /* Sine and cosine. */
    float key_color[4];
    float ambient_color[4];
    float fill_color[4]; /* Effective fill for the selected indirect mode. */
    float horizon_color[4];
    float irradiance_rgb[KHAOZ_RENDER_IRRADIANCE_COEFFICIENTS * 3u]; /* Coefficients in basis order. */
} khaoz_render_atmosphere_sample;

/* The primary disc is row zero when flagged. Subsequent visible extras retain list order. */
typedef struct khaoz_render_environment_settings {
    uint32_t flags;
    uint32_t disc_count;
    float sky_horizon[3];
    float sky_zenith[3];
    float sky_ground[3];
    float horizon_softness;
    khaoz_render_sky_disc discs[KHAOZ_RENDER_MAX_SKY_DISCS];
    khaoz_render_atmosphere_settings atmosphere;
    khaoz_render_atmosphere_sample sample;
} khaoz_render_environment_settings;

/* The parts of the water system the frame uses. */
enum khaoz_render_water_parts {
    KHAOZ_RENDER_WATER_PLANES = 1u << 0u,
    KHAOZ_RENDER_WATER_CLIPMAP = 1u << 1u,
    KHAOZ_RENDER_WATER_OCEAN = 1u << 2u,
    KHAOZ_RENDER_WATER_OPTICS = 1u << 3u,
    KHAOZ_RENDER_WATER_BATHYMETRY = 1u << 4u,
    KHAOZ_RENDER_WATER_COLUMN_LIGHT = 1u << 5u,
    KHAOZ_RENDER_WATER_VOLUMES = 1u << 6u,
    KHAOZ_RENDER_WATER_CAUSTICS = 1u << 7u,
    KHAOZ_RENDER_WATER_BOUNDED = 1u << 8u
};

/* The sea all water with FFT waves draws, or all zero without one. Its waves follow the frame's effect time. */
typedef struct khaoz_render_water_ocean {
    uint64_t spectrum_key;  /* The caller key of a water spectrum. */
    float choppiness;       /* Not negative. */
    float depth_metres;     /* Zero or less means deep water. */
    float foam_gain;        /* Not negative. */
    float foam_bias;        /* The Jacobian under which foam grows. */
    float foam_dissipation; /* Not negative, per second. */
    uint32_t reserved;
} khaoz_render_water_ocean;

/* The reflected palette is present whatever the background draws. Disc directions are unit vectors to the body. */
/* Invert the jittered raster view-projection before GPU clip correction. */
typedef struct khaoz_render_water_settings {
    uint32_t parts;
    uint32_t disc_count;
    float inverse_view_projection[16];
    float light_direction[4]; /* Unnormalized direction of travel. The last lane is zero. */
    float sky_horizon[4];
    float sky_zenith[4];
    float sky_ground[4]; /* RGB and horizon softness. A negative softness means no ground band. */
    khaoz_render_sky_disc discs[KHAOZ_RENDER_MAX_SKY_DISCS];
    float ocean_focus[4];           /* Onshore point, strength and wind radians. */
    float ocean_rotation_cosine[4]; /* Per cascade, then the domain warp in metres. */
    float ocean_rotation_sine[4];   /* Per cascade, then the domain warp wavelength. */
    float ocean_sector[4];          /* Sector count, then the cosine and sine of one sector. */
    float clipmap_cell_size;
    int32_t clipmap_ring_cells; /* As requested. The renderer rounds it to a ring it can build. */
    float clipmap_geomorph_band;
    uint32_t reserved;
    khaoz_render_water_ocean ocean;
} khaoz_render_water_settings;

enum khaoz_render_water_wave_source { KHAOZ_RENDER_WATER_PROCEDURAL = 0, KHAOZ_RENDER_WATER_FFT_OCEAN = 1 };

/* One distinct look after its overrides. Its row index is the look number. Angles are radians. */
typedef struct khaoz_render_water_look {
    float deep_color[4];
    float shallow_color[4];
    float horizon_color[4]; /* The evaluated atmosphere horizon when atmosphere is enabled. */
    float absorption[4];
    float foam_color[4];
    float wave_scale;
    float wave_speed;
    float normal_strength;
    float wave_warp_strength;
    float detail_fade_distance;
    float distant_detail_scale;
    float shallow_depth;
    float shore_fade_distance;
    float glint_strength;
    float glint_exponent;
    float opacity;
    float sky_reflection_strength;
    float sky_reflection_sun_strength;
    float glint_roughness;
    float glint_distant_roughness;
    float swell_amplitude;
    float swell_wavelength;
    float swell_direction;
    float swell_spread;
    float swell_steepness;
    float swell_speed;
    int32_t swell_components;
    float swell_seed;
    float foam_strength;
    float foam_crest_coverage;
    float foam_shore_width;
    float foam_pattern_scale;
    int32_t ripple_components;
    float ripple_lacunarity;
    float ripple_gain;
    float ripple_seed;
    float footprint_samples;
    float variance_to_roughness;
    float clipmap_band_limit_samples;
    float shoaling_strength;
    float shoaling_depth_scale;
    float surf_strength;
    float surf_band_width;
    float surf_crest_bias;
    float surf_trail_width;
    float surf_amplitude_collapse;
    uint32_t wave_source;
    /* All zero without column light. RGB extinction and scattering are per metre. */
    float column_extinction[4]; /* The last lane is one with column light. */
    float column_scattering[4]; /* The last lane is zero. */
    float column_albedo[4];     /* The last lane is zero. The renderer writes the noise phase there. */
    /* Nonzero dims the key light on lit receivers in the body, by absorption or by the extinction of column light. */
    uint32_t underwater_sunlight;
    float underwater_penumbra_per_metre;
    /* Nonzero with a positive strength and procedural waves throws moving bands of light on lit receivers below. */
    uint32_t underwater_caustics;
    float caustic_strength;
    float surf_breaker_index; /* Wave height over water depth where a crest breaks. */
    uint32_t reserved;
} khaoz_render_water_look;

#define KHAOZ_RENDER_WATER_NO_FOCUS 0xffffffffu
#define KHAOZ_RENDER_WATER_NO_OPTICS 0xffffffffu
#define KHAOZ_RENDER_WATER_GRID_RESOLUTION 97u
#define KHAOZ_RENDER_WATER_PLANE_SLOT_BYTES 1280u
#define KHAOZ_RENDER_WATER_GRID_SLICE_BYTES 112908u
#define KHAOZ_RENDER_WATER_CLIPMAP_MAX_LEVELS 10u
#define KHAOZ_RENDER_WATER_CLIPMAP_VERTEX_BYTES 28u
#define KHAOZ_RENDER_WATER_CAUSTIC_SLOT_BYTES 256u

/* The centre is absolute. A plane drawn through the focused grid names its row of focus axes, and one drawn */
/* through the clipmap grid carries its level count. A plane that uses neither carries zero levels. */
typedef struct khaoz_render_water_plane {
    float center[3];
    float half_extents[2];
    uint32_t look;
    uint32_t focus_axes;
    uint32_t clipmap_levels;
    uint32_t optics; /* Its row of optics bindings, or NO_OPTICS for the scene depth. */
    float floor_y;   /* Absolute. */
    uint32_t has_floor;
    uint32_t reserved;
} khaoz_render_water_plane;

/* A bounded surface draws the flat mesh of its key inside the water domain that mesh holds. */
/* Both matrices map between mesh space and render-relative space. */
typedef struct khaoz_render_water_surface {
    uint64_t mesh_key;
    float local_to_render[16];
    float render_to_local[16]; /* The inverse as the producer computed it. */
    float surface_y;           /* The still water height, relative to the render origin. */
    uint32_t look;
} khaoz_render_water_surface;

/* Grid line positions relative to the render origin, concentrated around the eye. */
typedef struct khaoz_render_water_focus_axes {
    float x[KHAOZ_RENDER_WATER_GRID_RESOLUTION];
    float z[KHAOZ_RENDER_WATER_GRID_RESOLUTION];
} khaoz_render_water_focus_axes;

/* The water depth every plane of the view lies over. The rectangle is absolute. */
typedef struct khaoz_render_water_bathymetry {
    uint64_t field_key; /* The caller key of a water bathymetry. */
    float center[2];
    float half_extents[2]; /* Positive. */
} khaoz_render_water_bathymetry;

/* Where a plane reads its optics field. The origin is absolute, with the rectangle's minimum corner in X and Z and */
/* the field's reference surface in Y. */
typedef struct khaoz_render_water_optics {
    uint64_t field_key; /* The caller key of a water optics field. */
    float origin[3];
    float size[2]; /* Positive. */
    uint32_t reserved;
} khaoz_render_water_optics;

/* Finds the water at the bottom of the screen, from which the caustic window reaches forward. Invert the unjittered */
/* view-projection before GPU clip correction. Without an inverse the window starts below the eye. */
typedef struct khaoz_render_water_caustic_view {
    float inverse_view_projection[16];
    uint32_t has_inverse;
    uint32_t reserved;
} khaoz_render_water_caustic_view;

/* Where the interior field of the view lies. Every length is relative to the render origin, and the cells per side */
/* come from the field, so a view whose field is gone cuts nothing. A key stands for one place in the world. A field */
/* that moves needs a new key, or the shadows that are kept hold the cut of the place before. */
typedef struct khaoz_render_interior_cut {
    uint64_t field_key;        /* The caller key of an interior field. */
    float window_min[2];       /* X and Z of the corner of the first cell. */
    float inverse_cell_size;   /* Cells per metre. */
    float base_height;         /* The height of code zero. */
    float inverse_height_step; /* Codes per metre. */
    uint32_t reserved;
} khaoz_render_interior_cut;

/* What the vertices of one submission of foliage read. The previous lanes hold the submission of the frame before, */
/* or this one again when there was none, and zero in a view that writes no motion. A record that reads no history */
/* puts this submission in them. */
typedef struct khaoz_render_foliage_uniforms {
    float focus_radius[4]; /* The focus and the draw radius. */
    float density[4];      /* The density near and far, then where thinning ends and how wide it is. */
    float fade_wind[4];    /* The band in which one instance fades, then the strength, speed and frequency of wind. */
    float wind_time[4];    /* The direction of the wind along X and Z, its clock and the band of the outer fade. */
    float interactors[16]; /* The position and radius of each. */
    float strengths[4];
    /* Blade pixels under which wind stops, metres per internal pixel at clip w 1, the same a frame before, zero. */
    float wind_fade[4];
    float agitation[4];
    float previous_focus[4]; /* W is the clock of the wind. */
    float previous_interactors[16];
    float previous_strengths[4];
    float previous_agitation[4];
} khaoz_render_foliage_uniforms;

enum khaoz_render_foliage_flags {
    KHAOZ_RENDER_FOLIAGE_ANCHORED = 1u << 0u, /* The instances stand in the space of an anchor. */
    KHAOZ_RENDER_FOLIAGE_UNCULLED = 1u << 1u  /* The camera's frustum does not take it out. */
};

/* A prefix of one patch as one submission draws it. The bounds are absolute. The view culls the sphere around their */
/* center, and one that is not finite stays. */
typedef struct khaoz_render_foliage_draw {
    uint64_t batch_key; /* The caller key of a foliage batch. A key without a live batch draws nothing. */
    uint32_t patch;     /* A row of that batch's patches. */
    uint32_t instance_count;
    uint32_t uniform_slot; /* A row of the foliage uniforms. */
    uint32_t flags;        /* khaoz_render_foliage_flags. */
    float bounds_min[3];
    float bounds_max[3];
    float cull_radius;
    uint32_t reserved;
} khaoz_render_foliage_draw;

/* An inverted hull. The transform is absolute, and the width pushes the vertices out along the outline normals. */
typedef struct khaoz_render_silhouette {
    uint64_t mesh_key;
    float transform[16];
    float color[4];
    float width;    /* World units. */
    uint32_t flags; /* KHAOZ_RENDER_RIGID_CUT_INSIDE_INTERIORS or zero. */
} khaoz_render_silhouette;

/* What hides the border of a target outline. */
enum khaoz_render_outline_occlusion { KHAOZ_RENDER_OUTLINE_SCENE_DEPTH = 0, KHAOZ_RENDER_OUTLINE_NOT_OCCLUDED = 1 };

enum khaoz_render_outline_part_kind { KHAOZ_RENDER_OUTLINE_RIGID = 0, KHAOZ_RENDER_OUTLINE_SKINNED = 1 };

/* One border around the union of its parts, which are a range of the outline part rows. */
typedef struct khaoz_render_outline_group {
    float color[4];
    float width; /* Display pixels. */
    uint32_t occlusion;
    uint32_t first_part;
    uint32_t part_count;
    /* The base 2 logarithm of the larger ratio of an internal extent to its display extent, negative when upscaled. */
    float internal_to_display_log2;
    uint32_t reserved;
} khaoz_render_outline_group;

/* A part of an outlined target. The mesh key is one of a rigid or of a skinned mesh, after the part's kind. */
typedef struct khaoz_render_outline_part {
    uint64_t mesh_key;
    int64_t anchor_x;
    int64_t anchor_y;
    int64_t anchor_z;
    float transform[16]; /* Absolute, or relative to the anchor with KHAOZ_RENDER_RIGID_ANCHORED. */
    float dissolve;
    float dissolve_complement;
    uint32_t kind;
    uint32_t flags; /* Of KHAOZ_RENDER_RIGID_ANCHORED and, for a rigid part, KHAOZ_RENDER_RIGID_CUT_INSIDE_INTERIORS. */
    /* The pose of a skinned part in the outline bones, whatever pose its body draws with. Zero for a rigid part. */
    uint32_t first_bone;
    uint32_t bone_count;
} khaoz_render_outline_part;

enum khaoz_render_quality_flags {
    KHAOZ_RENDER_QUALITY_FXAA = 1u << 0u,
    KHAOZ_RENDER_QUALITY_MIP_DOWNSAMPLE = 1u << 1u,
    KHAOZ_RENDER_QUALITY_MOTION = 1u << 2u,
    KHAOZ_RENDER_QUALITY_TEMPORAL_RESOLVE = 1u << 3u,
    KHAOZ_RENDER_QUALITY_MOTION_VISIBILITY = 1u << 4u
};

typedef struct khaoz_render_quality_settings {
    uint32_t render_scale;
    uint32_t pixelated;
    /* The device-resolved sample count. Zero defaults to one. */
    uint32_t sample_count;
    uint32_t flags;
} khaoz_render_quality_settings;

enum khaoz_render_debug_view {
    KHAOZ_RENDER_DEBUG_MOTION_VECTORS = 1,
    KHAOZ_RENDER_DEBUG_HISTORY = 2,
    KHAOZ_RENDER_DEBUG_DISOCCLUSION = 3,
    KHAOZ_RENDER_DEBUG_REACTIVE = 4,
    KHAOZ_RENDER_DEBUG_SHIMMER = 5
};

enum khaoz_render_history_detail { KHAOZ_RENDER_HISTORY_DISPLAY = 0, KHAOZ_RENDER_HISTORY_FINE = 1 };

/* Why a frame that asked for HISTORY_FINE keeps HISTORY_DISPLAY. A record sets only CREATION_FAILED itself. */
enum khaoz_render_history_fallback {
    KHAOZ_RENDER_HISTORY_FALLBACK_NONE = 0,
    KHAOZ_RENDER_HISTORY_FALLBACK_NO_RESOLVE = 1,
    KHAOZ_RENDER_HISTORY_FALLBACK_COLOR_ATTACHMENTS = 2,
    KHAOZ_RENDER_HISTORY_FALLBACK_PIXEL_BUDGET = 3,
    KHAOZ_RENDER_HISTORY_FALLBACK_TEXTURE_SIZE = 4,
    KHAOZ_RENDER_HISTORY_FALLBACK_CREATION_FAILED = 5
};

typedef struct khaoz_render_debug_settings {
    uint32_t mode;
} khaoz_render_debug_settings;

enum khaoz_render_temporal_reset {
    KHAOZ_RENDER_RESET_NONE = 0,
    KHAOZ_RENDER_RESET_FIRST_FRAME = 1,
    KHAOZ_RENDER_RESET_RESIZE = 2,
    KHAOZ_RENDER_RESET_RENDER_SCALE = 3,
    KHAOZ_RENDER_RESET_ANTI_ALIASING = 4,
    KHAOZ_RENDER_RESET_CUT_REQUESTED = 5,
    KHAOZ_RENDER_RESET_CUT_DETECTED = 6,
    KHAOZ_RENDER_RESET_DEVICE = 7,
    KHAOZ_RENDER_RESET_DETAIL = 8,
    KHAOZ_RENDER_RESET_AMBIENT_OCCLUSION = 9
};

/* Companion to Quality. Mode, preset and detail follow the Render3D enums. The producer evaluates */
/* the normalized forward angle with its own acos and supplies the strict cut comparison. */
typedef struct khaoz_render_temporal_settings {
    uint32_t active_at_begin;
    uint32_t aa_mode;
    float ssaa_factor;
    float viewport_scale;
    float upscale_ratio;
    float display_over_internal;
    float cut_distance;
    uint32_t turn_cut;
    uint32_t preset;
    uint32_t history_detail;
    float ao_radius;
    float ao_strength;
    uint32_t fused_transforms;
    uint32_t detail_fallback;
} khaoz_render_temporal_settings;

typedef struct khaoz_render_temporal_diagnostics {
    int64_t frame_index;
    int64_t resolve_index;
    uint32_t phase;
    uint32_t phase_count;
    float jitter_x;
    float jitter_y;
    uint32_t keyed_rigid;
    uint32_t collisions; /* Of rigid and skinned keys, which never collide with each other. */
    uint32_t history_valid;
    uint32_t last_reset;
    int32_t internal_width;
    int32_t internal_height;
    int32_t display_width;
    int32_t display_height;
    uint32_t preset;
    uint32_t history_detail;
    uint32_t detail_fallback;
    uint32_t debug_mode;
    uint32_t aa_mode;
    uint32_t active;
    uint32_t read_index;
    uint32_t write_index;
    uint32_t generation;
    uint32_t allocated;
    uint32_t motion_upload_bytes; /* The motion block and the rigid rows. Skins count in the record results. */
    uint32_t lit_visibility;
    uint32_t keyed_skinned;
    uint32_t reserved;
} khaoz_render_temporal_diagnostics;

enum khaoz_render_temporal_entry {
    KHAOZ_RENDER_TEMPORAL_ENTRY_NONE = 0,
    KHAOZ_RENDER_TEMPORAL_ENTRY_FUSED = 1, /* One pass, then the depth store. */
    KHAOZ_RENDER_TEMPORAL_ENTRY_SPLIT = 2  /* Prepare and accumulate. Prepare needs five color attachments. */
};

/* Companion to Temporal on every view of a resolving frame. The first view resolves. Later views supply zeros */
/* and their own internal_bloom. The producer limits the entry by its device and evaluates the mip bias pair and */
/* camera travel with its own math. */
typedef struct khaoz_render_temporal_resolve_settings {
    uint32_t entry;
    float sharpness; /* In [0, 1]. Zero skips the sharpen pass. */
    float mip_bias;
    float mip_scale;           /* Two to the power of mip_bias, less one. */
    float camera_travel;       /* Distance between the eyes of this view and the last recorded first view. */
    uint32_t counts_requested; /* Samples the resolve for diagnostic kind 20. */
    uint32_t internal_bloom;   /* Whether this view keeps bloom images at the internal size. */
    uint32_t reserved;
} khaoz_render_temporal_resolve_settings;

/* What the resolving view recorded. Absent when the last recorded view ran no resolve. */
typedef struct khaoz_render_temporal_resolve_diagnostics {
    int64_t frame_index;
    uint32_t entry;
    uint32_t history_valid;    /* The validity every pass of the record used. */
    uint32_t history_readable; /* Valid history with a view pair that reprojects. */
    uint32_t certified;        /* Both visibility images were fully lit, so the resolve skipped the visibility reads. */
    uint32_t upscaled;
    uint32_t sharpened;
    uint32_t history_detail;
    uint32_t detail_fallback;
    uint32_t visibility_fully_lit; /* The certificate stored with this frame's visibility. */
    uint32_t visibility_ready;
    float previous_jitter[2];
} khaoz_render_temporal_resolve_diagnostics;

/* A required feature with id n occupies bit n - 1. Unknown ids are refused at record. */
typedef struct khaoz_render_required_features {
    uint64_t bits;
} khaoz_render_required_features;

/* Required for billboard, beam, trail, overlay mesh and particle rows. */
/* The caller retains the cached display basis across views. */
typedef struct khaoz_render_effect_settings {
    float camera_forward[3];        /* Raw forward of this view. */
    uint32_t billboard_basis_valid; /* 1 after the first additive billboard or first recorded billboard view. */
    float billboard_right[3];
    uint32_t reserved0; /* Zero. */
    float billboard_up[3];
    uint32_t reserved1;      /* Zero. */
    float particle_right[4]; /* Fresh view basis, with a zero fourth lane. */
    float particle_up[4];
    float particle_inverse_raster[16]; /* Inverse of the jittered matrix before clip correction. */
    float particle_soft_fade;
    uint32_t particle_full_quality;
    uint32_t particle_reserved[2]; /* Zero. */
} khaoz_render_effect_settings;

typedef struct khaoz_render_display_billboard {
    float center[3]; /* Absolute world position. */
    float size;      /* Half-size in world units. */
    float color[4];
    uint32_t additive;    /* 0 alpha, 1 additive. */
    uint32_t reserved[3]; /* Zero. */
} khaoz_render_display_billboard;

typedef struct khaoz_render_beam {
    float a[3];        /* Absolute world endpoint. */
    float width;       /* Full width in world units. */
    float b[3];        /* Absolute world endpoint. */
    uint32_t reserved; /* Zero. */
    float core[4];
    float glow[4];
    float shape[4];     /* Core fraction of half-width, glow exponent, taper fraction of length, zero. */
    float animation[4]; /* Pulse radians/sec, pulse amplitude fraction, scroll cycles/sec, zero. */
} khaoz_render_beam;

typedef struct khaoz_render_trail_style {
    float color[4];
    float soft_edge;
    uint32_t first_sample;
    uint32_t sample_count;
    uint32_t additive; /* 0 alpha, 1 additive. */
} khaoz_render_trail_style;

typedef struct khaoz_render_trail_sample {
    float position[3]; /* Absolute world position. */
    float half_width;  /* In world units. */
    float facing[3];
    float alpha;
} khaoz_render_trail_sample;

typedef struct khaoz_render_textured_billboard {
    float center[3];    /* Absolute world position. */
    float size;         /* Half-size in world units. */
    float source_uv[4]; /* u0, v0, u1, v1. */
    float color[4];
    uint32_t texture_key; /* Nonzero caller key of a texture asset. */
    uint32_t additive;    /* 0 alpha, 1 additive. */
    uint32_t reserved[2]; /* Zero. */
} khaoz_render_textured_billboard;

typedef struct khaoz_render_textured_billboard_run {
    uint32_t texture_key;
    uint32_t additive;
    uint32_t first_vertex;
    uint32_t vertex_count;
} khaoz_render_textured_billboard_run;

enum khaoz_render_particle_flags {
    KHAOZ_RENDER_PARTICLE_ADDITIVE = 1,
    KHAOZ_RENDER_PARTICLE_LOOP = 2,
    KHAOZ_RENDER_PARTICLE_FLIP_U = 4,
    KHAOZ_RENDER_PARTICLE_FLIP_V = 8
};

typedef struct khaoz_render_particle {
    float center[3]; /* Absolute world position. */
    float size;      /* Half-size in world units. */
    float velocity[3];
    float rotation;
    float color[4];
    float shape[4]; /* Shape id, parameter, normalized age and seed. */
    float stretch;
    float soft_fade_scale;
    float frame;
    float motion_strength;
    uint64_t atlas_key;  /* A texture caller key, or zero for a procedural particle. */
    uint64_t motion_key; /* A texture caller key, or zero for a neutral motion sheet. */
    uint32_t columns;
    uint32_t rows;
    uint32_t flags; /* khaoz_render_particle_flags. */
    float orientation;
} khaoz_render_particle;

typedef struct khaoz_render_particle_run {
    uint32_t atlas_key;
    uint32_t motion_key;
    uint32_t first_instance;
    uint32_t instance_count;
} khaoz_render_particle_run;

typedef struct khaoz_render_overlay_mesh {
    uint64_t mesh_key;
    float world[16]; /* Absolute world transform. */
} khaoz_render_overlay_mesh;

/* A vertex in render-relative space. The block that carries it says how vertices group and which matrix applies. */
typedef struct khaoz_render_line_vertex {
    float position[3];
    float color[4];
} khaoz_render_line_vertex;

enum khaoz_render_image_kind {
    KHAOZ_RENDER_IMAGE_MODEL_FRAME = 1,
    KHAOZ_RENDER_IMAGE_RIGID_INSTANCES = 2,
    KHAOZ_RENDER_IMAGE_TONE = 3,
    KHAOZ_RENDER_IMAGE_EDGE = 4,
    KHAOZ_RENDER_IMAGE_FINAL = 5,
    KHAOZ_RENDER_IMAGE_STARFIELD = 6,
    KHAOZ_RENDER_IMAGE_DISPLAY_VIEW_PROJECTION = 7,
    KHAOZ_RENDER_IMAGE_DISPLAY_LINES = 8,
    KHAOZ_RENDER_IMAGE_POINT_LIGHTS = 9,
    KHAOZ_RENDER_IMAGE_POINT_CLUSTERS = 10,
    KHAOZ_RENDER_IMAGE_BLOOM_BRIGHT = 11,
    KHAOZ_RENDER_IMAGE_BLOOM_HORIZONTAL = 12,
    KHAOZ_RENDER_IMAGE_BLOOM_VERTICAL = 13,
    KHAOZ_RENDER_IMAGE_BLOOM_COMPOSITE = 14,
    KHAOZ_RENDER_IMAGE_PALETTE = 15,
    KHAOZ_RENDER_IMAGE_FXAA = 16,
    KHAOZ_RENDER_IMAGE_SKY = 17,
    KHAOZ_RENDER_IMAGE_ATMOSPHERE = 18,
    KHAOZ_RENDER_IMAGE_ATMOSPHERE_IRRADIANCE = 19,
    KHAOZ_RENDER_IMAGE_RIGID_MATERIALS =
        20, /* Per mesh run: float4 emissive, float cutoff, uint32 set 0 override mask. */
    KHAOZ_RENDER_IMAGE_DISTORTION_FRAME = 21,
    KHAOZ_RENDER_IMAGE_DISTORTION_INSTANCES = 22,
    KHAOZ_RENDER_IMAGE_DISTORTION_APPLY = 23,
    KHAOZ_RENDER_IMAGE_TRANSITION_SOLID = 24,
    KHAOZ_RENDER_IMAGE_TRANSITION_CROSSFADE = 25,
    KHAOZ_RENDER_IMAGE_MOTION_FRAME = 26,
    KHAOZ_RENDER_IMAGE_MOTION_SLOTS = 27,
    KHAOZ_RENDER_IMAGE_MOTION_TRANSFORMS = 28,
    KHAOZ_RENDER_IMAGE_DECAL_FRAME = 29, /* A 256-byte slot for blobs, then one for ground decals. */
    KHAOZ_RENDER_IMAGE_BLOB_DECAL_INSTANCES = 30,
    KHAOZ_RENDER_IMAGE_GROUND_DECAL_INSTANCES = 31,
    KHAOZ_RENDER_IMAGE_AMBIENT_OCCLUSION = 32,
    KHAOZ_RENDER_IMAGE_TEMPORAL_RESOLVE = 33, /* As prepared. A record without readable history uploads another form. */
    KHAOZ_RENDER_IMAGE_TEMPORAL_DEPTH_STORE = 34,
    KHAOZ_RENDER_IMAGE_SHARPEN = 35,
    /* A 256-byte slot per skin the camera or a light sees, when the vertex shader deforms them. */
    KHAOZ_RENDER_IMAGE_SKINNED_HEADERS = 36,
    /* The 64-byte vertices of those skins in row order, and a 128-byte rigid instance per skin, when the CPU does. */
    KHAOZ_RENDER_IMAGE_DEFORMED_VERTICES = 37,
    KHAOZ_RENDER_IMAGE_DEFORMED_INSTANCES = 38,
    /* A 1280-byte slot per queued plane, then one per bounded surface. A culled plane's slot is zero. */
    KHAOZ_RENDER_IMAGE_WATER_SLOTS = 39,
    KHAOZ_RENDER_IMAGE_WATER_QUADS = 40,
    KHAOZ_RENDER_IMAGE_WATER_GRIDS = 41,
    /* A record count per cluster, 32 record numbers per cluster and the 48-byte records. */
    KHAOZ_RENDER_IMAGE_WATER_VOLUMES = 42,
    KHAOZ_RENDER_IMAGE_SILHOUETTES = 43,        /* A 256-byte slot per queued hull. */
    KHAOZ_RENDER_IMAGE_OUTLINE_PARTS = 44,      /* A 256-byte slot per drawn part, in submission order. */
    KHAOZ_RENDER_IMAGE_OUTLINE_COMPOSITES = 45, /* 48 bytes per group that draws a part. */
    /* An 8192-byte slot per drawn skinned part, in order: its bones, then identities. Empty with cpu_skinning. */
    KHAOZ_RENDER_IMAGE_OUTLINE_PALETTES = 46,
    /* A 256-byte slot per body with a caustic layer, in queue order, and the 12-byte patches of their light sheets. */
    KHAOZ_RENDER_IMAGE_WATER_CAUSTIC_SLOTS = 47,
    KHAOZ_RENDER_IMAGE_WATER_CAUSTIC_INSTANCES = 48,
    /* The 64-byte vertices of the drawn skinned parts in part order. Empty without cpu_skinning. */
    KHAOZ_RENDER_IMAGE_OUTLINE_VERTICES = 49,
    /* A 256-byte slot per bounded surface with its two matrices, of which the shader reads 128 bytes. */
    KHAOZ_RENDER_IMAGE_WATER_SURFACE_TRANSFORMS = 50,
    KHAOZ_RENDER_IMAGE_DISPLAY_FILLS = 60,
    KHAOZ_RENDER_IMAGE_DEPTH_LINES = 61,
    /* 36-byte position, UV and color vertices, in additive then alpha draw order. */
    KHAOZ_RENDER_IMAGE_DISPLAY_BILLBOARDS = 62,
    /* 84-byte beam vertices with world-relative positions, UVs and the resolved style. */
    KHAOZ_RENDER_IMAGE_BEAMS = 63,
    /* 40-byte position, UV including soft edge, and color vertices, in additive then alpha draw order. */
    KHAOZ_RENDER_IMAGE_TRAILS = 64,
    KHAOZ_RENDER_IMAGE_OVERLAY_MESHES = 65,          /* A 256-byte slot in sorted order with 128 bytes used per draw. */
    KHAOZ_RENDER_IMAGE_TEXTURED_BILLBOARDS = 66,     /* 36-byte vertices in sorted draw order. */
    KHAOZ_RENDER_IMAGE_TEXTURED_BILLBOARD_RUNS = 67, /* khaoz_render_textured_billboard_run in draw order. */
    KHAOZ_RENDER_IMAGE_PARTICLE_INSTANCES = 68,      /* 96-byte instances in sorted draw order. */
    KHAOZ_RENDER_IMAGE_PARTICLE_FRAME = 69,          /* 192-byte frame uniform. */
    KHAOZ_RENDER_IMAGE_PARTICLE_RUNS = 70,           /* khaoz_render_particle_run in draw order. */
    /* A 512-byte slot per submission with the 288 bytes of its row, as submitted. */
    KHAOZ_RENDER_IMAGE_FOLIAGE_SLOTS = 88,
    /* The khaoz_render_foliage_draw rows of live batches the camera sees, in submission order. */
    KHAOZ_RENDER_IMAGE_FOLIAGE_DRAWS = 89
};

enum khaoz_render_diagnostic_kind {
    KHAOZ_RENDER_DIAGNOSTIC_DIRECTIONAL_SHADOW = 1,
    KHAOZ_RENDER_DIAGNOSTIC_CASCADE_DEPTH_IMAGE = 2,   /* Needs KEEPS_UPLOADS. */
    KHAOZ_RENDER_DIAGNOSTIC_CASCADE_RECEIVER_TAIL = 3, /* Needs KEEPS_UPLOADS. */
    /* One uint32_t with the allocated scene raster attachment sample count. */
    KHAOZ_RENDER_DIAGNOSTIC_SCENE_RASTER_SAMPLES = 4,
    KHAOZ_RENDER_DIAGNOSTIC_POINT_CLUSTERS = 5,
    KHAOZ_RENDER_DIAGNOSTIC_COLOR_GRADE_FAILURE = 6,
    KHAOZ_RENDER_DIAGNOSTIC_POINT_SHADOW = 7,
    KHAOZ_RENDER_DIAGNOSTIC_POINT_SHADOW_FACES = 8,     /* Needs KEEPS_UPLOADS. */
    KHAOZ_RENDER_DIAGNOSTIC_POINT_SHADOW_RECEIVERS = 9, /* Needs KEEPS_UPLOADS. */
    KHAOZ_RENDER_DIAGNOSTIC_POINT_SHADOW_LIGHTS = 10,   /* Needs KEEPS_UPLOADS. */
    KHAOZ_RENDER_DIAGNOSTIC_POINT_SHADOW_LAYOUT = 11,
    KHAOZ_RENDER_DIAGNOSTIC_ATMOSPHERE_COUNTS = 12,
    KHAOZ_RENDER_DIAGNOSTIC_ATMOSPHERE_TRANSMITTANCE = 13,
    KHAOZ_RENDER_DIAGNOSTIC_ATMOSPHERE_MULTIPLE_SCATTERING = 14,
    KHAOZ_RENDER_DIAGNOSTIC_ATMOSPHERE_SKY_VIEW = 15,
    KHAOZ_RENDER_DIAGNOSTIC_TEMPORAL = 16,
    KHAOZ_RENDER_DIAGNOSTIC_AMBIENT_OCCLUSION_FAILURE = 17,
    KHAOZ_RENDER_DIAGNOSTIC_TEMPORAL_RESOLVE = 18,
    KHAOZ_RENDER_DIAGNOSTIC_HISTORY_DETAIL_FAILURE = 19,
    KHAOZ_RENDER_DIAGNOSTIC_TEMPORAL_COUNTS = 20,
    /* One uint32_t with the clipmap grids a view with water built. A view without water has none. */
    KHAOZ_RENDER_DIAGNOSTIC_WATER_CLIPMAP_REBUILDS = 21,
    /* The 28-byte vertices and the uint32_t indices of those grids, in queue order. Both need KEEPS_UPLOADS. */
    KHAOZ_RENDER_DIAGNOSTIC_WATER_CLIPMAP_VERTICES = 22,
    KHAOZ_RENDER_DIAGNOSTIC_WATER_CLIPMAP_INDICES = 23,
    /* One khaoz_render_water_column. A view without a plane that lights the column has none. */
    KHAOZ_RENDER_DIAGNOSTIC_WATER_COLUMN = 24,
    /* A 256-byte slot per cascade and kept skin, cascade by cascade, when the vertex shader deforms a caster. */
    /* Needs KEEPS_UPLOADS. */
    KHAOZ_RENDER_DIAGNOSTIC_CASCADE_SKIN_SLOTS = 25,
    /* A 256-byte slot per kept skin, when a point shadow row draws one that the vertex shader deforms. */
    /* Needs KEEPS_UPLOADS. */
    KHAOZ_RENDER_DIAGNOSTIC_POINT_SKIN_SLOTS = 26,
    /* The r32 depths of the cascade atlas as it stands. Reading waits for the GPU, so submit the list first. */
    KHAOZ_RENDER_DIAGNOSTIC_CASCADE_ATLAS = 27,
    /* What the record uploaded as the last pose of the kept skins, relative to this render origin. An 8448-byte */
    /* slot per skin with its world and then its bones, when the vertex shader deforms and the view writes motion. */
    /* Needs KEEPS_UPLOADS. */
    KHAOZ_RENDER_DIAGNOSTIC_PREVIOUS_SKIN_PALETTES = 28,
    /* The same as the 12-byte position of each deformed vertex, when the CPU deforms. Needs KEEPS_UPLOADS. */
    KHAOZ_RENDER_DIAGNOSTIC_PREVIOUS_SKIN_POSITIONS = 29,
    /* The rg16 float motion of each internal pixel. A view that writes none has none. Submit the list first. */
    KHAOZ_RENDER_DIAGNOSTIC_MOTION_TARGET = 30,
    /* The r8 coverage of the last outline group of the record, at the internal size. A record without one has none. */
    /* Submit the list first. */
    KHAOZ_RENDER_DIAGNOSTIC_OUTLINE_COVERAGE = 31,
    /* One khaoz_render_water_volumes, all zero without a body that dims its receivers. */
    KHAOZ_RENDER_DIAGNOSTIC_WATER_VOLUMES = 32,
    /* One khaoz_render_water_caustics. A view without a body that opts in to caustics has none. */
    KHAOZ_RENDER_DIAGNOSTIC_WATER_CAUSTICS = 33,
    /* The rgba16 atlases of the caustics as they stand, once a record has drawn them: where the light of each */
    /* 0.125 m of a surface lands, and how dense it is. Reading waits for the GPU, so submit the list first. */
    KHAOZ_RENDER_DIAGNOSTIC_WATER_CAUSTIC_FIELD = 34,
    KHAOZ_RENDER_DIAGNOSTIC_WATER_CAUSTIC_MAP = 35,
    /* The rgba16 image the water samples for the FFT ocean as it stands, once a record has evolved one: an array */
    /* with the displacement of each cascade, then the slope, foam and Jacobian of each. The rows of a layer come */
    /* with those of its smaller levels, which only the clipmap grid asks for. Submit the list first. */
    KHAOZ_RENDER_DIAGNOSTIC_WATER_OCEAN_MAP = 36,
    /* One float of foam per texel of each cascade, accumulated over the recorded frames. */
    KHAOZ_RENDER_DIAGNOSTIC_WATER_OCEAN_FOAM = 37,
    /* The rg16 float coverage and the r32 depth of what the scene leaves visible of the last group it can hide. */
    KHAOZ_RENDER_DIAGNOSTIC_OUTLINE_VISIBLE = 38,
    KHAOZ_RENDER_DIAGNOSTIC_OUTLINE_VISIBLE_DEPTH = 39,
    /* A khaoz_render_ground_draw per ground run in draw order. Needs KEEPS_UPLOADS. */
    KHAOZ_RENDER_DIAGNOSTIC_GROUND_DRAWS = 64,
    /* The scene color at the internal size, after a multisample resolve and before a temporal one, with any smaller */
    /* levels. Submit the list first. */
    KHAOZ_RENDER_DIAGNOSTIC_SCENE_COLOR = 65,
    /* One khaoz_render_foliage_stats. A view without foliage to see or to cast has none. */
    KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE = 68,
    /* The uploaded 512-byte slots, those past the last submission included. Needs KEEPS_UPLOADS. */
    KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_SLOTS = 69,
    /* A khaoz_render_foliage_call per draw, in order. Needs KEEPS_UPLOADS. */
    KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_CALLS = 70,
    /* One khaoz_render_foliage_shadow_stats. A view without casting foliage has none. */
    KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_SHADOW = 71,
    /* The uploaded 256-byte slot of each cascade. Needs KEEPS_UPLOADS, as the three below. */
    KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_CASCADE_SLOTS = 72,
    /* A khaoz_render_foliage_call per draw into the cascades, one cascade after the other. */
    KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_CASCADE_CALLS = 73,
    /* The 128-byte rigid instances of the casting plants that this record wrote, batch after batch. */
    /* An anchored batch has none, because a lamp draws its own instances. */
    KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_POINT_INSTANCES = 74,
    /* A khaoz_render_foliage_point_run per run, each drawn once into every face of its row. */
    KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_POINT_RUNS = 75,
    /* The 256-byte anchor block of each batch that this record wrote one for, in the order of their first row. Needs */
    /* KEEPS_UPLOADS. */
    KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_ANCHORS = 76,
    /* The last recorded frame's single-sample depth, as packed floats, on Metal. Submit the list first. */
    KHAOZ_RENDER_DIAGNOSTIC_SCENE_DEPTH = 77,
    /* The last recorded frame's R32Float depth colour. Submit the list first. */
    KHAOZ_RENDER_DIAGNOSTIC_SCENE_DEPTH_COLOR = 78,
    /* The 80-byte FFT parameter upload and the packed water slots. Needs KEEPS_UPLOADS. */
    KHAOZ_RENDER_DIAGNOSTIC_OCEAN_PARAMETERS = 79,
    KHAOZ_RENDER_DIAGNOSTIC_WATER_SLOTS = 80
};

/* A run of ground as the record bound it. */
typedef struct khaoz_render_ground_draw {
    uint64_t mesh_key;
    uint64_t material_key; /* The caller key of the ground material. */
    uint32_t program;      /* khaoz_assets_program. */
    uint32_t instance_count;
} khaoz_render_ground_draw;

typedef struct khaoz_render_foliage_stats {
    uint32_t patch_count;          /* Patches that were drawn, with one draw each. */
    uint32_t uniform_upload_bytes; /* Of every slot the buffer holds, used or not. */
    uint64_t instance_count;
    uint64_t instance_upload_bytes; /* Of the batches that no record before this one saw. */
    uint64_t triangle_count;
    uint32_t reads_history; /* Whether the previous lanes went up as submitted. */
    uint32_t reserved;
} khaoz_render_foliage_stats;

typedef struct khaoz_render_foliage_call {
    uint64_t batch_key;
    uint32_t patch;
    uint32_t first_instance;
    uint32_t instance_count;
    uint32_t index_count;
    uint32_t slot_offset; /* The dynamic offset of its uniforms, in bytes. */
    uint32_t opaque;      /* Whether its mesh draws without a texture, a cutoff and a tangent basis. A call into a */
                          /* cascade says instead whether it casts without a cutout. */
} khaoz_render_foliage_call;

typedef struct khaoz_render_foliage_shadow_stats {
    uint32_t cascade_draw_counts[KHAOZ_RENDER_MAX_CASCADES]; /* One for each patch the cascade reaches. */
    uint64_t cascade_instance_count;
    uint64_t cascade_triangle_count;
    uint64_t point_upload_bytes;
    uint32_t point_draw_count; /* Counted among the face draws of the point shadows too. */
    uint32_t caster_count;     /* Casting patches with a live batch and mesh. */
} khaoz_render_foliage_shadow_stats;

/* Neighbouring plants of one mesh that a lamp sees, in their rest pose. */
typedef struct khaoz_render_foliage_point_run {
    uint64_t batch_key;
    uint64_t mesh_key;
    uint32_t light;          /* Its row of the packet. */
    uint32_t first_instance; /* Among the casting plants of the batch, or among all plants of an anchored one. */
    uint32_t instance_count;
    uint32_t reserved;
} khaoz_render_foliage_point_run;

/* How a record made the scene color before water readable. */
enum khaoz_render_water_column_path {
    KHAOZ_RENDER_WATER_COLUMN_MSAA_RESOLVE = 1,
    KHAOZ_RENDER_WATER_COLUMN_SINGLE_SAMPLE_COPY = 2
};

typedef struct khaoz_render_water_column {
    uint32_t planes; /* Queued planes, seen or not, and bounded surfaces whose look lights the column. */
    uint32_t path;
} khaoz_render_water_column;

/* Bodies that dim the key light. References leave out clusters above 32 bodies, which scan every record. */
typedef struct khaoz_render_water_volumes {
    uint32_t record_count;
    uint32_t dropped_record_count; /* Bodies past the first 4096. */
    uint32_t reference_count;
    uint32_t overflowed_cluster_count;
} khaoz_render_water_volumes;

/* Queued bodies whose look opts in to caustics, seen or not. */
typedef struct khaoz_render_water_caustics {
    uint32_t opted_in_planes;
    uint32_t drawn_planes;    /* Bodies with a layer. */
    uint32_t ocean_planes;    /* Bodies without procedural waves, which never get one. */
    uint32_t overflow_planes; /* Bodies in the window that found all four layers taken. */
    uint32_t layers;
    uint32_t reserved;
    /* What the lit receivers read: the corner of the window, its reciprocal extent and the layers of the atlas. */
    /* All zero when the record drew no caustics or had no cluster image. */
    float receiver_window[4];
} khaoz_render_water_caustics;

typedef struct khaoz_render_atmosphere_counts {
    uint32_t static_builds;
    uint32_t sky_view_draws;
} khaoz_render_atmosphere_counts;

/* What the last record with counts_requested sampled on a 32 by 18 grid of 16 samples a cell, 9216 in all. */
/* Later records without a request keep it. Reading waits for the GPU, so submit that record's list first. */
typedef struct khaoz_render_temporal_counts {
    int64_t frame_index;
    uint32_t disoccluded_samples;
    uint32_t reactive_samples;
    uint32_t clipped_samples;
    uint32_t reserved;
} khaoz_render_temporal_counts;

typedef struct khaoz_render_prepare_results {
    uint64_t packet_digest;
    uint32_t block_count;
    uint32_t rigid_instance_count;
    uint32_t drawn_skinned_count; /* Live skins the camera sees. Shadow-only skins are in neither count. */
    uint32_t culled_skinned_count;
} khaoz_render_prepare_results;

/* Optional grade preparation failure from a successful record that fell back to plain tonemap. */
typedef struct khaoz_render_grade_failure {
    khaoz_status status;
    uint32_t reason;     /* khaoz_render_reason for program lookup or khaoz_assets_reason for creation. */
    uint32_t gpu_reason; /* Nested khaoz_gpu_reason, or zero. */
} khaoz_render_grade_failure;

/* Optional creation failure from a successful record that fell back to the ordinary opaque output. */
/* A first view then compares zero ambient occlusion settings. A later view keeps what the first compared. */
typedef struct khaoz_render_ambient_occlusion_failure {
    khaoz_status status;
    uint32_t reason;     /* RECORD_GPU_FAILURE, or the program lookup's khaoz_render_reason. */
    uint32_t gpu_reason; /* Nested khaoz_gpu_reason, or zero. */
} khaoz_render_ambient_occlusion_failure;

/* Optional creation failure from a successful record that asked for HISTORY_FINE and kept HISTORY_DISPLAY. */
/* Both temporal diagnostics of that record report the Display detail and HISTORY_FALLBACK_CREATION_FAILED. */
typedef struct khaoz_render_history_detail_failure {
    khaoz_status status;
    uint32_t reason;     /* RECORD_GPU_FAILURE, or the program lookup's khaoz_render_reason. */
    uint32_t gpu_reason; /* Nested khaoz_gpu_reason, or zero. */
} khaoz_render_history_detail_failure;

enum khaoz_render_record_flags { KHAOZ_RENDER_RECORD_MEASURE_PASS_TIMINGS = 1u };

/* CPU wall time in nanoseconds. A group outside the recording is zero. */
typedef struct khaoz_render_pass_timings {
    uint64_t shadow_depth_ns;
    uint64_t model_ns;
    uint64_t transparents_ns;
    uint64_t post_ns;
} khaoz_render_pass_timings;

typedef struct khaoz_render_record_results {
    uint32_t recorded_pass_count;
    uint32_t recorded_draw_count;
    /* Rigid and skinned geometry, foliage, silhouettes, target outlines with their masks, decals, ambient occlusion, */
    /* background, distortion sprites, display lines, one for a queue of water planes, three for each body with a */
    /* caustic layer, and the outline and resolve draws of a temporal resolve. */
    uint32_t scene_draw_count;
    uint32_t drawn_rigid_instance_count;   /* Instances submitted to indexed draws. */
    uint32_t visible_rigid_instance_count; /* Main-pass visibility includes retained stale keys. */
    uint32_t culled_rigid_instance_count;
    uint32_t shadow_only_rigid_instance_count;
    uint32_t rigid_instance_upload_bytes; /* Includes every packed instance slot. */
    uint64_t rigid_triangle_count;
    uint64_t skinned_triangle_count;
    uint32_t drawn_skinned_instance_count; /* Skins submitted to indexed draws of the view and of each cascade. */
    /* Bones of every kept skin, a 128-byte header of each drawn one, and 64 bytes for each caster in each cascade, */
    /* or 160 for a dissolving one. Point shadow slots are not counted. A view that keeps a skin and writes motion */
    /* adds 8448 bytes for each slot its buffer of last poses holds, used or not. Zero when the CPU deforms, and */
    /* UINT32_MAX for more bytes than 32 bits name. */
    uint32_t skinned_upload_bytes;
    /* Deformed vertices and an instance of every kept skin, and 12 bytes a vertex for its last position in a view */
    /* that writes motion. Zero when the vertex shader deforms. */
    uint64_t skinned_stream_upload_bytes;
    khaoz_render_pass_timings pass_timings; /* Zero without KHAOZ_RENDER_RECORD_MEASURE_PASS_TIMINGS. */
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
/* ENVIRONMENT_DISC_COUNT, ENVIRONMENT_FOG_TAP_COUNT, WATER_DISC_COUNT and WATER_LEVEL_COUNT: maximum and */
/* supplied nested count. */
/* WATER_ROW: rows in the block a water plane names a row of, and the row it names. */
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
/* permits post, quality, feature, directional shadow settings, shadow capture and environment (kind 6) records, */
/* rigid and display line streams, point-light rows (kind 12), a cluster-view record (kind 13), */
/* palette rows (kind 14), point shadow settings (kind 15), distortion rows and settings (16 and 17), */
/* temporal settings (18), prior rigid submissions missing a successful record (19), motion debug (7), */
/* shadow blobs (20), ground decals (21) and their settings (22), ambient occlusion (23), temporal resolve */
/* settings (24), skinned rows (25), the bone palette they index (26), skinning settings (27), water settings (28), */
/* looks (29), planes (30), focus axes (31), prior skinned submissions missing a successful record (32) and the */
/* bones they index (33), a bathymetry (34), optics bindings (35), the view of the caustics (36), bounded water */
/* surfaces (61), an interior cut (62), foliage uniforms (70), the patches drawn with them (71) and those that cast */
/* a shadow (72). */
/* A bathymetry key without a live field counts as none, and a plane whose optics key has none is not drawn. Nor is */
/* a bounded surface whose mesh is gone or holds no domain. Ocean water whose spectrum key has no live spectrum */
/* refuses the record with KHAOZ_ASSETS_REASON_STALE. An interior cut whose field key has no live field, or */
/* whose window is not finite, cuts nothing. Nor is a patch drawn whose batch or mesh is gone. */
/* Each water plane names a row of looks and, where it uses them, of focus axes and optics. Prepare refuses a missing */
/* row with WATER_ROW, more than MAX_SKY_DISCS reflected discs with WATER_DISC_COUNT, more than */
/* WATER_CLIPMAP_MAX_LEVELS levels with WATER_LEVEL_COUNT and more planes than a clipmap buffer holds at their */
/* largest grid with BLOCK_COUNT. BLOCK_COUNT also refuses more bounded surfaces, or parts of outline groups, than */
/* still fit the buffer their slots go to, the first outline group whose drawn skins find no room for their poses, */
/* and the first skin in view or casting that finds none for its slot of 8448 bytes, whether a shadow map keeps the */
/* caster or not. Both count in slots, or with CPU skinning in deformed vertices. descriptor_value names the skin or */
/* group, expected what still fits and actual what it asks for. */
/* A foliage row past the uniforms of the packet is refused with FOLIAGE_SLOT, one past the patches of its live batch */
/* with FOLIAGE_PATCH, one without instances, or with more than its patch holds, with FOLIAGE_COUNT, and a */
/* casting row whose patch casts none with FOLIAGE_CASTER. A row whose ANCHORED flag its live batch does not share is */
/* refused with FOLIAGE_ANCHOR. */
/* Kind 19 replays the entire eligible generation from the preceding Begin when a packet was dropped, */
/* refused or followed by further submissions. Eligibility is fixed at draw submission. */
/* Kinds 32 and 33 do the same for skinned draws. Each stream is replayed on its own, so a packet carries the one */
/* whose draws no record delivered. Their rows are held to the bone limit and range of kind 25, but to no mesh. */
/* BACKGROUND_SKY requires ENVIRONMENT_SKY. BACKGROUND_ATMOSPHERE requires both ENVIRONMENT_SKY and */
/* ENVIRONMENT_ATMOSPHERE. Missing matching producer settings are refused at record with FEATURE_UNPORTED */
/* for Sky (2) or Atmosphere (3). The environment disc count is bounded by MAX_SKY_DISCS (8). When */
/* ENVIRONMENT_ATMOSPHERE is set, the aerial shadow tap count is bounded by MAX_FOG_SHADOW_SAMPLES (16). */
/* Prepare refuses out-of-range counts with ENVIRONMENT_DISC_COUNT or ENVIRONMENT_FOG_TAP_COUNT. */
/* The palette has up to 64 RGBA float rows at stride 16, used only with POST_QUANTIZE. POST_DITHER requires */
/* quantization. Bloom uses POST_BLOOM and FXAA uses QUALITY_FXAA. A grade request carries HDR, a nonzero look */
/* caller key and strength in (0, 1]. An unresolved key or refused optional grade preparation selects plain */
/* tonemap. An explicit post requirement without matching settings is refused at record. */
/* AmbientOcclusion (11) requires a positive finite radius, a strength in (0, 1], HDR and one sample, with or */
/* without a temporal resolve. When the device refuses its images, framebuffers, sets or pipelines, that */
/* record uses the ordinary opaque output and reports diagnostic kind 17. A driver that runs out of memory, */
/* host memory included, refuses in the same way. Only device loss and a failed allocation of the library */
/* itself refuse the record. */
/* PointLights (16) requires */
/* a nonempty light stream. Supply the backend-corrected raster inverse, the camera forward and the fused */
/* policy in kind 13. For perspective supply log(far / near) and 23 interior split depths. An absent inverse */
/* selects complete-list lighting. A look that dims lit receivers or throws caustics on them needs kind 13 too, */
/* with or without lights, and reaches none without its inverse. Kind 15 owns the point shadow enable flag, */
/* layout, filter and budgets. */
/* A nonzero light shadow mode with that flag set implies PointShadows (17). */
/* In shadow settings, supply the active split depths for each possible live cascade count and the hold angle */
/* from the last held direction in the directional diagnostic. Use positive infinity to adopt immediately. */
/* Metadata is checked before reading payloads. Keep bytes unchanged and readable throughout this call. */
/* The digest is FNV-1a in table order, hashing each block's kind and size as 32-bit little-endian values, */
/* then its size bytes of payload, including record padding. */
/* Start at 14695981039346656037, XOR each unsigned byte, then multiply by 1099511628211 modulo 2^64. */
/* Header, offsets, revisions, other table fields, gaps and trailing bytes are excluded. */
/* Results are zeroed on refusal, and the last successful prepare remains published. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_render_prepare(khaoz_renderer_token renderer, const void* packet,
                                                       uint32_t packet_size, khaoz_render_prepare_results* results,
                                                       khaoz_render_refusal* refusal);

/* Diagnostics copy of a shader-layout image from the last successful prepare. A null destination with zero */
/* capacity queries the byte count. An absent image has size zero. Image layouts follow the shaders. */
/* A record whose ambient occlusion request the device refuses changes the published images until the next */
/* prepare: AMBIENT_OCCLUSION is absent, and the motion and TEMPORAL_RESOLVE images are those of the frame */
/* without the request. A record that replaces the history or refuses HISTORY_FINE changes none, although */
/* its uploads differ. */
/* PACKED_IMAGE_KIND, PACKED_IMAGE_CAPACITY and FRAME_NOT_PREPARED set renderer and device. */
/* They carry the requested kind in descriptor_value. PACKED_IMAGE_CAPACITY sets expected to the required */
/* bytes and actual to the supplied capacity (zero for null), and still returns the image size. An image larger */
/* than 32 bits can name is refused that way too, and returns zero. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_render_copy_packed_image(khaoz_renderer_token renderer, void* destination,
                                                                 uint32_t capacity, uint32_t* size, uint32_t kind,
                                                                 khaoz_render_refusal* refusal);

/* Copies diagnostics from the last successful record on the renderer's creating thread. */
/* Pass a null destination with zero capacity to query the size. An absent payload has size zero, and so has an */
/* upload that the renderer was not asked to keep. */
/* Atmosphere LUTs return packed RGBA16F rows only when atmosphere was enabled in the last successful record. */
/* Submit that list before requesting the texels. Texel copies require a live device. The size query and */
/* capacity check use the recorded metadata and can run after device loss or teardown. */
/* Device refusals during texel copies set renderer, device and the requested kind in descriptor_value. */
/* DEVICE_UNAVAILABLE covers a device lost during the readback. */
/* FRAME_NOT_RECORDED takes precedence over RECORDED_DIAGNOSTICS_KIND. Both leave size zero. */
/* These and RECORDED_DIAGNOSTICS_CAPACITY set renderer, device and the requested kind in descriptor_value. */
/* A capacity refusal returns the required size and sets expected and actual to required and supplied bytes. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_render_copy_recorded_diagnostics(khaoz_renderer_token renderer,
                                                                         void* destination, uint32_t capacity,
                                                                         uint32_t* size, uint32_t kind,
                                                                         khaoz_render_refusal* refusal);

/* The host retains its command list and target. The target must match the declared color formats, depth */
/* format and sample count. The GPU backend checks compatibility when the first host-target draw records. */
/* Recording refuses the lowest unported feature before using either host token. The feature set combines the */
/* declared bits with Sky or Atmosphere from background, LDR when HDR is disabled, the active post */
/* filters, DirectionalIndirect for directional indirect_mode, MSAA for sample_count above one, */
/* MipDownsample for its quality flag, and Supersampling for MatchViewport when the internal */
/* extent exceeds the display extent on either axis. */
/* Shadow effective_mode KHAOZ_RENDER_SHADOW_MAP implies KeyShadowMap (14). Native supports it when */
/* resolution is at least 256, cascade_count is 1 to 4, their product fits in uint32_t, and the */
/* optional shadow capture count is at most 4. */
/* A nonempty point-light block implies PointLights (16). With point shadows enabled in the point shadow */
/* settings, a nonzero shadow mode implies PointShadows (17). A valid settings record and request stream */
/* admit it. Call khaoz_render_begin_point_shadows at the frame boundary to adopt prior demand. */
/* A shadow blob that keeps a visible radius and alpha implies BlobShadows (15) and a nonempty ground decal */
/* block implies GroundDecals (18). Both need decal settings with a defined quality. */
/* Water planes, bounded surfaces or any water part imply Water (19). It is native with WATER_PLANES whenever planes */
/* are queued, WATER_BOUNDED whenever surfaces are, WATER_OCEAN whenever the look of either has FFT waves, and either */
/* focus axes or clipmap levels for each plane whose waves displace it. WATER_CLIPMAP also gives the ocean maps their */
/* smaller levels, so a view whose only ocean is bounded sets it to get them. The looks of planes decide which bodies */
/* dim their lit receivers, so WATER_VOLUMES asks for nothing more. Bounded surfaces draw last and are never culled. */
/* The record of ocean water evolves the one sea of the renderer, seen or not. Its foam grows over the time since */
/* the last recorded ocean, at most 0.1 seconds, and a refused record leaves that time where it was. The foam is */
/* written in place, so a host that submits the list of such a record has grown it by one step. */
/* Foliage rows imply Foliage (36). It is native without an anchored row. */
/* Temporal render_scale only sets size. QUALITY_MOTION selects single-sample rigid motion and implies */
/* Temporal (10). The first view of a frame with QUALITY_TEMPORAL_RESOLVE resolves, and is native with */
/* a fused or split entry and one sample. A split entry also needs a device with five color attachments, */
/* and HISTORY_FINE one with six. Fine overrides the entry and reports fused. Anything else refuses with */
/* Temporal. When the device refuses something only Fine needs, that record resolves Display history, */
/* resets it with RESET_DETAIL if it was valid and reports diagnostic kind 19. The next frame compares the */
/* detail that was recorded. Device loss and a failed allocation of the library itself refuse the record. */
/* DebugView (33) needs motion for DEBUG_MOTION_VECTORS and a resolving frame for the views after it, which */
/* only the resolving view draws. */
/* Use one frame_index per Begin across repeated views. */
/* Recording a prepared packet that resolves again repeats its first record. It writes the same history */
/* pair and uses the validity, visibility certificate and previous jitter that record used. A repeat keeps */
/* the output of a refused ambient occlusion or Fine request, which only the first record reports. */
/* RECORD_GPU_FAILURE identifies the renderer and device, carries the GPU reason in descriptor_value, */
/* and stores the target and command list tokens in expected and actual. Results are zeroed on refusal. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_render_record(khaoz_renderer_token renderer, khaoz_gpu_handle host_command_list,
                                                      khaoz_gpu_handle host_target, uint32_t flags,
                                                      khaoz_render_record_results* results,
                                                      khaoz_render_refusal* refusal);

/* Apply a directional atlas layout at the frame boundary. A failed replacement retains the live atlas. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_render_configure_shadow_layout(khaoz_renderer_token renderer,
                                                                       const khaoz_render_shadow_layout* layout,
                                                                       khaoz_render_refusal* refusal);

/* At Begin, apply the last successful frame's point shadow demand using the current settings. */
/* Failure describes the refused request while the leading dimensions describe the retained atlas. */
/* log_refusal is one for the first report of a new atlas refusal. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_render_begin_point_shadows(khaoz_renderer_token renderer,
                                                                   const khaoz_render_point_shadow_settings* settings,
                                                                   khaoz_render_point_shadow_layout* layout,
                                                                   khaoz_render_refusal* refusal);

/* Synchronous diagnostics read between frames. Copies the atlas as tightly packed R32Float rows. */
/* Zero capacity with a null destination queries the byte count. A missing atlas has size zero. */
/* Size and capacity checks use metadata, including after device loss or teardown. Texel copies require a live */
/* device. DEVICE_UNAVAILABLE covers a device lost during the readback. Device and capacity refusals set */
/* renderer, device and the requested atlas selector in descriptor_value. A capacity refusal returns the */
/* required size and sets expected and actual to the required and supplied byte counts. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_render_copy_point_shadow_atlas(khaoz_renderer_token renderer, void* destination,
                                                                       uint32_t capacity, uint32_t* size,
                                                                       uint32_t transient,
                                                                       khaoz_render_refusal* refusal);

#ifdef __cplusplus
}
#endif

#endif
