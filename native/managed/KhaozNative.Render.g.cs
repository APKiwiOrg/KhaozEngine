using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace KhaozEngine.Native.Interop;

internal enum khaoz_render_reason
{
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
    KHAOZ_RENDER_REASON_SKIN_BONE_COUNT = 46,
    KHAOZ_RENDER_REASON_SKIN_BONE_RANGE = 47,
    KHAOZ_RENDER_REASON_SKIN_BONE_INDEX = 48,
    KHAOZ_RENDER_REASON_WATER_DISC_COUNT = 49,
    KHAOZ_RENDER_REASON_WATER_ROW = 50,
    KHAOZ_RENDER_REASON_WATER_LEVEL_COUNT = 51,
    KHAOZ_RENDER_REASON_OUTLINE_PART_RANGE = 52,
    KHAOZ_RENDER_REASON_OUTLINE_PART_BONES = 53,
    KHAOZ_RENDER_REASON_EFFECT_BLEND = 80,
    KHAOZ_RENDER_REASON_TRAIL_SAMPLE_RANGE = 81,
    KHAOZ_RENDER_REASON_TRAIL_SEGMENT_COUNT = 82,
    KHAOZ_RENDER_REASON_EFFECT_TEXTURE_KEY = 83,
    KHAOZ_RENDER_REASON_PARTICLE_GRID = 84,
    KHAOZ_RENDER_REASON_PARTICLE_TEXTURE_KEY = 85,
    KHAOZ_RENDER_REASON_FOLIAGE_SLOT = 98,
    KHAOZ_RENDER_REASON_FOLIAGE_PATCH = 99,
    KHAOZ_RENDER_REASON_FOLIAGE_COUNT = 100,
    KHAOZ_RENDER_REASON_FOLIAGE_CASTER = 101,
    KHAOZ_RENDER_REASON_FOLIAGE_ANCHOR = 102,
}

internal enum khaoz_render_feature
{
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
    KHAOZ_RENDER_FEATURE_PROGRESSIVE_UPLOAD = 47,
}

internal enum khaoz_render_block_kind
{
    KHAOZ_RENDER_BLOCK_FRAME_VIEW = 1,
    KHAOZ_RENDER_BLOCK_RIGID_INSTANCES = 2,
    KHAOZ_RENDER_BLOCK_POST_SETTINGS = 3,
    KHAOZ_RENDER_BLOCK_SHADOW_SETTINGS = 4,
    KHAOZ_RENDER_BLOCK_QUALITY_SETTINGS = 5,
    KHAOZ_RENDER_BLOCK_ENVIRONMENT_SETTINGS = 6,
    KHAOZ_RENDER_BLOCK_DEBUG_SETTINGS = 7,
    KHAOZ_RENDER_BLOCK_TRANSITION_SETTINGS = 8,
    KHAOZ_RENDER_BLOCK_REQUIRED_FEATURES = 9,
    KHAOZ_RENDER_BLOCK_DISPLAY_LINES = 10,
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
    KHAOZ_RENDER_BLOCK_DISPLAY_FILLS = 40,
    KHAOZ_RENDER_BLOCK_DEPTH_LINES = 41,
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
    KHAOZ_RENDER_BLOCK_FOLIAGE_CASTERS = 72,
}

internal enum khaoz_render_rigid_flags
{
    KHAOZ_RENDER_RIGID_ANCHORED = ((int)(1U << 0)),
    KHAOZ_RENDER_RIGID_CASTS_SHADOWS = ((int)(1U << 1)),
    KHAOZ_RENDER_RIGID_SHADOW_ONLY = ((int)(1U << 2)),
    KHAOZ_RENDER_RIGID_INVERT_SHADOW_DISSOLVE = ((int)(1U << 3)),
    KHAOZ_RENDER_RIGID_DYNAMIC_SHADOW = ((int)(1U << 4)),
    KHAOZ_RENDER_RIGID_CUT_INSIDE_INTERIORS = ((int)(1U << 5)),
    KHAOZ_RENDER_RIGID_EARLY_CULLED = ((int)(1U << 6)),
    KHAOZ_RENDER_RIGID_MAIN_PASS_CULLED = ((int)(1U << 7)),
    KHAOZ_RENDER_RIGID_SKIP_MOTION_WRITE = ((int)(1U << 8)),
}

internal enum khaoz_render_shadow_mode
{
    KHAOZ_RENDER_SHADOW_OFF = 0,
    KHAOZ_RENDER_SHADOW_BLOB = 1,
    KHAOZ_RENDER_SHADOW_MAP = 2,
}

internal partial struct khaoz_render_shadow_settings
{
    [NativeTypeName("uint32_t")]
    public uint requested_mode;

    [NativeTypeName("uint32_t")]
    public uint effective_mode;

    [NativeTypeName("uint32_t")]
    public uint resolution;

    [NativeTypeName("uint32_t")]
    public uint cascade_count;

    [NativeTypeName("uint32_t")]
    public uint cascade_culling;

    [NativeTypeName("int32_t")]
    public int cull_merge_gap;

    [NativeTypeName("uint32_t")]
    public uint terrain_casts_shadows;

    [NativeTypeName("uint32_t")]
    public uint fused_transforms;

    public float near_distance;

    public float max_distance;

    public float strength;

    public float normal_offset;

    public float constant_bias;

    public float slope_bias;

    public float blend;

    public float hold_texels;

    public float hold_caster_height;

    [NativeTypeName("float[3]")]
    public _camera_forward_e__FixedBuffer camera_forward;

    [NativeTypeName("float[4]")]
    public _blob_color_e__FixedBuffer blob_color;

    public float blob_opacity;

    public float blob_edge_softness;

    public float blob_fade_height;

    public float blob_ground_y_tolerance;

    public float blob_ground_max_step;

    [NativeTypeName("uint32_t")]
    public uint has_inverse_view_projection;

    [NativeTypeName("float[16]")]
    public _inverse_view_projection_e__FixedBuffer inverse_view_projection;

    [NativeTypeName("float[3]")]
    public _light_direction_e__FixedBuffer light_direction;

    [NativeTypeName("float[16]")]
    public _light_rotation_e__FixedBuffer light_rotation;

    [NativeTypeName("float[16]")]
    public _inverse_light_rotation_e__FixedBuffer inverse_light_rotation;

    [NativeTypeName("uint32_t")]
    public uint reserved;

    [NativeTypeName("float[16]")]
    public _cascade_split_depths_e__FixedBuffer cascade_split_depths;

    public float light_hold_angle;

    [NativeTypeName("uint32_t")]
    public uint reserved_math;

    [InlineArray(3)]
    public partial struct _camera_forward_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _blob_color_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(16)]
    public partial struct _inverse_view_projection_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(3)]
    public partial struct _light_direction_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(16)]
    public partial struct _light_rotation_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(16)]
    public partial struct _inverse_light_rotation_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(16)]
    public partial struct _cascade_split_depths_e__FixedBuffer
    {
        public float e0;
    }
}

internal partial struct khaoz_render_shadow_capture
{
    [NativeTypeName("uint32_t")]
    public uint count;

    [NativeTypeName("float[16]")]
    public _centers_and_radii_e__FixedBuffer centers_and_radii;

    [NativeTypeName("float[12]")]
    public _caster_mins_e__FixedBuffer caster_mins;

    [NativeTypeName("float[12]")]
    public _caster_maxes_e__FixedBuffer caster_maxes;

    [NativeTypeName("uint32_t")]
    public uint reserved;

    [InlineArray(16)]
    public partial struct _centers_and_radii_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(12)]
    public partial struct _caster_mins_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(12)]
    public partial struct _caster_maxes_e__FixedBuffer
    {
        public float e0;
    }
}

internal partial struct khaoz_render_shadow_layout
{
    [NativeTypeName("uint32_t")]
    public uint resolution;

    [NativeTypeName("uint32_t")]
    public uint cascade_count;
}

internal enum khaoz_render_shadow_pass_flags
{
    KHAOZ_RENDER_SHADOW_RENDERED = ((int)(1U << 0)),
    KHAOZ_RENDER_SHADOW_HAD_PREVIOUS = ((int)(1U << 1)),
    KHAOZ_RENDER_SHADOW_RESOLUTION_CHANGED = ((int)(1U << 2)),
    KHAOZ_RENDER_SHADOW_LIGHT_MATRIX_CHANGED = ((int)(1U << 3)),
    KHAOZ_RENDER_SHADOW_CASTER_DATA_CHANGED = ((int)(1U << 4)),
    KHAOZ_RENDER_SHADOW_ANY_SKINNED_CASTER = ((int)(1U << 5)),
    KHAOZ_RENDER_SHADOW_SKINNED_CASTERS_CLEARED = ((int)(1U << 6)),
}

internal partial struct khaoz_render_shadow_diagnostics
{
    [NativeTypeName("uint32_t")]
    public uint flags;

    [NativeTypeName("uint32_t")]
    public uint cascade_count;

    [NativeTypeName("uint32_t")]
    public uint caster_candidates;

    [NativeTypeName("uint32_t")]
    public uint rigid_draw_calls;

    [NativeTypeName("int32_t[4]")]
    public _rigid_span_counts_e__FixedBuffer rigid_span_counts;

    [NativeTypeName("int32_t[4]")]
    public _cascade_caster_counts_e__FixedBuffer cascade_caster_counts;

    [NativeTypeName("float[3]")]
    public _held_light_direction_e__FixedBuffer held_light_direction;

    [NativeTypeName("uint32_t")]
    public uint has_held_light;

    [NativeTypeName("uint32_t")]
    public uint skinned_caster_count;

    [NativeTypeName("uint32_t")]
    public uint skinned_draw_calls;

    [InlineArray(4)]
    public partial struct _rigid_span_counts_e__FixedBuffer
    {
        public int e0;
    }

    [InlineArray(4)]
    public partial struct _cascade_caster_counts_e__FixedBuffer
    {
        public int e0;
    }

    [InlineArray(3)]
    public partial struct _held_light_direction_e__FixedBuffer
    {
        public float e0;
    }
}

internal enum khaoz_render_point_light_flags
{
    KHAOZ_RENDER_POINT_LIGHT_ANCHORED = ((int)(1U << 0)),
}

internal enum khaoz_render_point_shadow_mode
{
    KHAOZ_RENDER_POINT_SHADOW_NONE = 0,
    KHAOZ_RENDER_POINT_SHADOW_STATIC = 1,
    KHAOZ_RENDER_POINT_SHADOW_DYNAMIC = 2,
}

internal partial struct khaoz_render_point_light
{
    [NativeTypeName("float[4]")]
    public _position_radius_e__FixedBuffer position_radius;

    [NativeTypeName("float[4]")]
    public _color_intensity_e__FixedBuffer color_intensity;

    [NativeTypeName("int64_t")]
    public long anchor_x;

    [NativeTypeName("int64_t")]
    public long anchor_y;

    [NativeTypeName("int64_t")]
    public long anchor_z;

    [NativeTypeName("int64_t")]
    public long shadow_key;

    [NativeTypeName("float[3]")]
    public _exclusion_min_e__FixedBuffer exclusion_min;

    [NativeTypeName("float[3]")]
    public _exclusion_max_e__FixedBuffer exclusion_max;

    public float near_radius;

    [NativeTypeName("uint32_t")]
    public uint flags;

    [NativeTypeName("uint32_t")]
    public uint shadow_mode;

    [NativeTypeName("uint32_t")]
    public uint reserved;

    [InlineArray(4)]
    public partial struct _position_radius_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _color_intensity_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(3)]
    public partial struct _exclusion_min_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(3)]
    public partial struct _exclusion_max_e__FixedBuffer
    {
        public float e0;
    }
}

internal partial struct khaoz_render_point_cluster_view
{
    [NativeTypeName("float[16]")]
    public _inverse_raster_view_projection_e__FixedBuffer inverse_raster_view_projection;

    [NativeTypeName("float[3]")]
    public _camera_forward_e__FixedBuffer camera_forward;

    [NativeTypeName("uint32_t")]
    public uint has_inverse;

    [NativeTypeName("uint32_t")]
    public uint fused_transforms;

    [NativeTypeName("uint32_t")]
    public uint reserved;

    public float perspective_log_range;

    [NativeTypeName("float[23]")]
    public _perspective_split_depths_e__FixedBuffer perspective_split_depths;

    [InlineArray(16)]
    public partial struct _inverse_raster_view_projection_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(3)]
    public partial struct _camera_forward_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(23)]
    public partial struct _perspective_split_depths_e__FixedBuffer
    {
        public float e0;
    }
}

internal partial struct khaoz_render_point_shadow_settings
{
    [NativeTypeName("uint32_t")]
    public uint enabled;

    [NativeTypeName("uint32_t")]
    public uint face_resolution;

    [NativeTypeName("uint32_t")]
    public uint row_floor;

    [NativeTypeName("uint32_t")]
    public uint static_budget;

    [NativeTypeName("uint32_t")]
    public uint dynamic_budget;

    [NativeTypeName("uint32_t")]
    public uint filter;

    public float bias;

    public float slope_bias;

    public float light_size;

    public float max_penumbra;

    public float projection_scale;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal enum khaoz_render_point_shadow_failure
{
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
    KHAOZ_RENDER_POINT_SHADOW_FRAME_FACES = 11,
}

internal partial struct khaoz_render_point_shadow_layout
{
    [NativeTypeName("uint32_t")]
    public uint face_resolution;

    [NativeTypeName("uint32_t")]
    public uint base_rows;

    [NativeTypeName("uint32_t")]
    public uint transient_rows;

    [NativeTypeName("uint32_t")]
    public uint failure;

    [NativeTypeName("uint32_t")]
    public uint requested_face_resolution;

    [NativeTypeName("uint32_t")]
    public uint requested_rows;

    [NativeTypeName("uint32_t")]
    public uint static_requests;

    [NativeTypeName("uint32_t")]
    public uint log_refusal;
}

internal partial struct khaoz_render_point_shadow_diagnostics
{
    [NativeTypeName("uint32_t")]
    public uint shadowed_lights;

    [NativeTypeName("uint32_t")]
    public uint static_rebuilds;

    [NativeTypeName("uint32_t")]
    public uint dynamic_renders;

    [NativeTypeName("uint32_t")]
    public uint transient_demand;

    [NativeTypeName("uint32_t")]
    public uint transient_rows_rendered;

    [NativeTypeName("uint32_t")]
    public uint transient_rigid_draws;

    [NativeTypeName("uint32_t")]
    public uint rigid_fallback_rows;

    [NativeTypeName("uint32_t")]
    public uint rigid_transition_rows;

    [NativeTypeName("uint32_t")]
    public uint face_draws;

    [NativeTypeName("uint32_t")]
    public uint slots_in_use;

    [NativeTypeName("uint32_t")]
    public uint dynamic_skinned_draws;

    [NativeTypeName("uint32_t")]
    public uint transient_skinned_draws;

    [NativeTypeName("uint32_t")]
    public uint fallback_skinned_draws;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal enum khaoz_render_point_cluster_projection
{
    KHAOZ_RENDER_POINT_CLUSTER_INVALID = 0,
    KHAOZ_RENDER_POINT_CLUSTER_ORTHOGRAPHIC = 1,
    KHAOZ_RENDER_POINT_CLUSTER_PERSPECTIVE = 2,
}

internal partial struct khaoz_render_point_cluster_diagnostics
{
    [NativeTypeName("uint32_t")]
    public uint submitted_light_count;

    [NativeTypeName("uint32_t")]
    public uint cluster_count;

    [NativeTypeName("uint32_t")]
    public uint light_reference_count;

    [NativeTypeName("uint32_t")]
    public uint overflowed_cluster_count;

    [NativeTypeName("uint32_t")]
    public uint projection;

    public float near_depth;

    public float far_depth;
}

internal enum khaoz_render_renderer_flags
{
    KHAOZ_RENDER_RENDERER_KEEPS_UPLOADS = ((int)(1U << 0)),
}

internal partial struct khaoz_render_renderer_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("khaoz_gpu_handle")]
    public ulong device;

    [NativeTypeName("uint32_t")]
    public uint backend;

    [NativeTypeName("uint32_t")]
    public uint host_color_count;

    [NativeTypeName("uint32_t[8]")]
    public _host_color_formats_e__FixedBuffer host_color_formats;

    [NativeTypeName("uint32_t")]
    public uint host_depth_format;

    [NativeTypeName("uint32_t")]
    public uint host_sample_count;

    [NativeTypeName("uint32_t")]
    public uint flags;

    [NativeTypeName("uint32_t")]
    public uint reserved;

    [InlineArray(8)]
    public partial struct _host_color_formats_e__FixedBuffer
    {
        public uint e0;
    }
}

internal partial struct khaoz_render_packet_header
{
    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint32_t")]
    public uint header_size;

    [NativeTypeName("uint32_t")]
    public uint total_size;

    [NativeTypeName("uint32_t")]
    public uint block_count;
}

internal partial struct khaoz_render_packet_block
{
    [NativeTypeName("uint32_t")]
    public uint kind;

    [NativeTypeName("uint32_t")]
    public uint offset;

    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint count;

    [NativeTypeName("uint32_t")]
    public uint stride;

    [NativeTypeName("uint32_t")]
    public uint revision;
}

internal partial struct khaoz_render_frame_view
{
    [NativeTypeName("int64_t")]
    public long frame_index;

    [NativeTypeName("float[16]")]
    public _absolute_view_projection_e__FixedBuffer absolute_view_projection;

    [NativeTypeName("float[16]")]
    public _view_e__FixedBuffer view;

    [NativeTypeName("float[16]")]
    public _projection_e__FixedBuffer projection;

    [NativeTypeName("float[16]")]
    public _view_projection_e__FixedBuffer view_projection;

    [NativeTypeName("float[3]")]
    public _render_origin_e__FixedBuffer render_origin;

    [NativeTypeName("float[2]")]
    public _jitter_pixels_e__FixedBuffer jitter_pixels;

    [NativeTypeName("float[2]")]
    public _jitter_clip_e__FixedBuffer jitter_clip;

    [NativeTypeName("float[3]")]
    public _camera_position_e__FixedBuffer camera_position;

    [NativeTypeName("int32_t")]
    public int viewport_x;

    [NativeTypeName("int32_t")]
    public int viewport_y;

    [NativeTypeName("int32_t")]
    public int viewport_width;

    [NativeTypeName("int32_t")]
    public int viewport_height;

    [NativeTypeName("int32_t")]
    public int internal_width;

    [NativeTypeName("int32_t")]
    public int internal_height;

    [NativeTypeName("int32_t")]
    public int display_width;

    [NativeTypeName("int32_t")]
    public int display_height;

    [NativeTypeName("uint32_t")]
    public uint camera_cut;

    public float effect_time_seconds;

    [InlineArray(16)]
    public partial struct _absolute_view_projection_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(16)]
    public partial struct _view_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(16)]
    public partial struct _projection_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(16)]
    public partial struct _view_projection_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(3)]
    public partial struct _render_origin_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(2)]
    public partial struct _jitter_pixels_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(2)]
    public partial struct _jitter_clip_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(3)]
    public partial struct _camera_position_e__FixedBuffer
    {
        public float e0;
    }
}

internal partial struct khaoz_render_rigid_instance
{
    [NativeTypeName("uint64_t")]
    public ulong mesh_key;

    [NativeTypeName("uint64_t")]
    public ulong motion_key;

    [NativeTypeName("int64_t")]
    public long anchor_x;

    [NativeTypeName("int64_t")]
    public long anchor_y;

    [NativeTypeName("int64_t")]
    public long anchor_z;

    [NativeTypeName("float[16]")]
    public _transform_e__FixedBuffer transform;

    [NativeTypeName("float[4]")]
    public _tint_e__FixedBuffer tint;

    [NativeTypeName("float[4]")]
    public _emissive_e__FixedBuffer emissive;

    [NativeTypeName("float[4]")]
    public _dissolve_edge_color_e__FixedBuffer dissolve_edge_color;

    public float specular;

    public float shininess;

    public float dissolve;

    public float dissolve_edge_width;

    public float dissolve_complement;

    [NativeTypeName("uint32_t")]
    public uint flags;

    [InlineArray(16)]
    public partial struct _transform_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _tint_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _emissive_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _dissolve_edge_color_e__FixedBuffer
    {
        public float e0;
    }
}

internal partial struct khaoz_render_skinned_instance
{
    [NativeTypeName("uint64_t")]
    public ulong mesh_key;

    [NativeTypeName("uint64_t")]
    public ulong motion_key;

    [NativeTypeName("float[16]")]
    public _transform_e__FixedBuffer transform;

    [NativeTypeName("float[4]")]
    public _tint_e__FixedBuffer tint;

    [NativeTypeName("float[4]")]
    public _emissive_e__FixedBuffer emissive;

    [NativeTypeName("float[4]")]
    public _dissolve_edge_color_e__FixedBuffer dissolve_edge_color;

    public float specular;

    public float shininess;

    public float dissolve;

    public float dissolve_edge_width;

    public float dissolve_complement;

    [NativeTypeName("uint32_t")]
    public uint flags;

    [NativeTypeName("uint32_t")]
    public uint first_bone;

    [NativeTypeName("uint32_t")]
    public uint bone_count;

    [InlineArray(16)]
    public partial struct _transform_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _tint_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _emissive_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _dissolve_edge_color_e__FixedBuffer
    {
        public float e0;
    }
}

internal partial struct khaoz_render_bone_matrix
{
    [NativeTypeName("float[16]")]
    public _matrix_e__FixedBuffer matrix;

    [InlineArray(16)]
    public partial struct _matrix_e__FixedBuffer
    {
        public float e0;
    }
}

internal partial struct khaoz_render_skinning_settings
{
    [NativeTypeName("uint32_t")]
    public uint cpu_skinning;

    [NativeTypeName("uint32_t")]
    public uint fused_transforms;
}

internal partial struct khaoz_render_distortion_sprite
{
    [NativeTypeName("float[3]")]
    public _position_e__FixedBuffer position;

    public float size;

    [NativeTypeName("uint32_t")]
    public uint shape;

    public float shape_param;

    public float life_norm;

    public float seed;

    public float strength;

    public float rotation;

    [NativeTypeName("uint32_t")]
    public uint orientation;

    public float soft_fade_scale;

    [InlineArray(3)]
    public partial struct _position_e__FixedBuffer
    {
        public float e0;
    }
}

internal partial struct khaoz_render_distortion_settings
{
    [NativeTypeName("float[16]")]
    public _inverse_view_projection_e__FixedBuffer inverse_view_projection;

    [NativeTypeName("float[3]")]
    public _camera_right_e__FixedBuffer camera_right;

    [NativeTypeName("float[3]")]
    public _camera_up_e__FixedBuffer camera_up;

    public float soft_fade;

    [NativeTypeName("uint32_t")]
    public uint divisor;

    [InlineArray(16)]
    public partial struct _inverse_view_projection_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(3)]
    public partial struct _camera_right_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(3)]
    public partial struct _camera_up_e__FixedBuffer
    {
        public float e0;
    }
}

internal partial struct khaoz_render_shadow_blob
{
    [NativeTypeName("float[3]")]
    public _position_e__FixedBuffer position;

    public float ground_y;

    public float radius;

    public float strength;

    public float height_above_ground;

    [NativeTypeName("uint32_t")]
    public uint reserved;

    [InlineArray(3)]
    public partial struct _position_e__FixedBuffer
    {
        public float e0;
    }
}

internal enum khaoz_render_decal_shape
{
    KHAOZ_RENDER_DECAL_CIRCLE = 0,
    KHAOZ_RENDER_DECAL_RING = 1,
    KHAOZ_RENDER_DECAL_BEAM = 2,
    KHAOZ_RENDER_DECAL_CONE = 3,
    KHAOZ_RENDER_DECAL_ARC = 4,
}

internal enum khaoz_render_decal_blend
{
    KHAOZ_RENDER_DECAL_ALPHA = 0,
    KHAOZ_RENDER_DECAL_ADDITIVE = 1,
}

internal enum khaoz_render_decal_pattern
{
    KHAOZ_RENDER_DECAL_SOLID = 0,
    KHAOZ_RENDER_DECAL_SCROLLING_NOISE = 1,
    KHAOZ_RENDER_DECAL_RADIAL_NOISE = 2,
    KHAOZ_RENDER_DECAL_MOLTEN_CRACKS = 3,
}

internal partial struct khaoz_render_ground_decal
{
    [NativeTypeName("float[3]")]
    public _center_e__FixedBuffer center;

    public float rotation;

    [NativeTypeName("float[4]")]
    public _size_e__FixedBuffer size;

    [NativeTypeName("float[4]")]
    public _fill_color_e__FixedBuffer fill_color;

    [NativeTypeName("float[4]")]
    public _outline_color_e__FixedBuffer outline_color;

    [NativeTypeName("float[4]")]
    public _accent_color_e__FixedBuffer accent_color;

    [NativeTypeName("int32_t")]
    public int shape;

    [NativeTypeName("int32_t")]
    public int blend;

    [NativeTypeName("int32_t")]
    public int pattern;

    [NativeTypeName("uint32_t")]
    public uint void_fallback;

    public float edge_thickness;

    public float fill_fraction;

    public float flash_add;

    public float y_tolerance;

    public float max_step;

    public float feather_width;

    public float pattern_speed;

    public float pattern_scale;

    public float pattern_param;

    public float interior_dim;

    public float rim_glow;

    public float sweep_glow;

    public float sparkle;

    public float runner;

    public float base_fill;

    public float edge_erosion;

    public float void_dim;

    [NativeTypeName("uint32_t")]
    public uint reserved;

    [InlineArray(3)]
    public partial struct _center_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _size_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _fill_color_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _outline_color_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _accent_color_e__FixedBuffer
    {
        public float e0;
    }
}

internal enum khaoz_render_decal_quality
{
    KHAOZ_RENDER_DECAL_FULL = 1,
    KHAOZ_RENDER_DECAL_REDUCED = 2,
}

internal partial struct khaoz_render_decal_settings
{
    [NativeTypeName("float[16]")]
    public _inverse_view_projection_e__FixedBuffer inverse_view_projection;

    [NativeTypeName("uint32_t")]
    public uint quality;

    [NativeTypeName("uint32_t")]
    public uint fused_transforms;

    [InlineArray(16)]
    public partial struct _inverse_view_projection_e__FixedBuffer
    {
        public float e0;
    }
}

internal partial struct khaoz_render_ambient_occlusion
{
    [NativeTypeName("float[16]")]
    public _inverse_projection_e__FixedBuffer inverse_projection;

    public float radius;

    public float strength;

    [NativeTypeName("uint32_t")]
    public uint has_inverse_projection;

    [NativeTypeName("uint32_t")]
    public uint reserved;

    [InlineArray(16)]
    public partial struct _inverse_projection_e__FixedBuffer
    {
        public float e0;
    }
}

internal enum khaoz_render_transition_style
{
    KHAOZ_RENDER_TRANSITION_SOLID = 0,
    KHAOZ_RENDER_TRANSITION_FROZEN_CROSSFADE = 1,
}

internal partial struct khaoz_render_transition_settings
{
    [NativeTypeName("uint32_t")]
    public uint active;

    [NativeTypeName("uint32_t")]
    public uint style;

    public float cover;

    [NativeTypeName("uint32_t")]
    public uint reset_generation;

    [NativeTypeName("float[4]")]
    public _color_e__FixedBuffer color;

    [InlineArray(4)]
    public partial struct _color_e__FixedBuffer
    {
        public float e0;
    }
}

internal enum khaoz_render_post_flags
{
    KHAOZ_RENDER_POST_HDR = ((int)(1U << 0)),
    KHAOZ_RENDER_POST_OUTLINE = ((int)(1U << 1)),
    KHAOZ_RENDER_POST_DISTANCE_FADE = ((int)(1U << 2)),
    KHAOZ_RENDER_POST_TRANSPARENT = ((int)(1U << 3)),
    KHAOZ_RENDER_POST_BLOOM = ((int)(1U << 4)),
    KHAOZ_RENDER_POST_QUANTIZE = ((int)(1U << 5)),
    KHAOZ_RENDER_POST_DITHER = ((int)(1U << 6)),
}

internal enum khaoz_render_background
{
    KHAOZ_RENDER_BACKGROUND_SOLID = 0,
    KHAOZ_RENDER_BACKGROUND_STARFIELD = 1,
    KHAOZ_RENDER_BACKGROUND_SKY = 2,
    KHAOZ_RENDER_BACKGROUND_ATMOSPHERE = 3,
}

internal enum khaoz_render_scale
{
    KHAOZ_RENDER_SCALE_FIXED_INTERNAL = 0,
    KHAOZ_RENDER_SCALE_MATCH_VIEWPORT = 1,
    KHAOZ_RENDER_SCALE_TEMPORAL = 2,
}

internal enum khaoz_render_indirect_mode
{
    KHAOZ_RENDER_INDIRECT_UNIFORM = 0,
    KHAOZ_RENDER_INDIRECT_DIRECTIONAL = 1,
}

internal partial struct khaoz_render_palette_entry
{
    [NativeTypeName("float[4]")]
    public _rgba_e__FixedBuffer rgba;

    [InlineArray(4)]
    public partial struct _rgba_e__FixedBuffer
    {
        public float e0;
    }
}

internal partial struct khaoz_render_post_settings
{
    [NativeTypeName("float[3]")]
    public _key_direction_e__FixedBuffer key_direction;

    [NativeTypeName("float[3]")]
    public _fill_direction_e__FixedBuffer fill_direction;

    [NativeTypeName("float[4]")]
    public _key_color_e__FixedBuffer key_color;

    [NativeTypeName("float[4]")]
    public _fill_color_e__FixedBuffer fill_color;

    [NativeTypeName("float[4]")]
    public _ambient_color_e__FixedBuffer ambient_color;

    [NativeTypeName("float[4]")]
    public _clear_color_e__FixedBuffer clear_color;

    [NativeTypeName("float[4]")]
    public _outline_color_e__FixedBuffer outline_color;

    public float exposure;

    public float chroma_preservation;

    public float outline_depth_threshold;

    public float outline_normal_threshold;

    public float outline_fade_start;

    public float outline_fade_end;

    [NativeTypeName("uint32_t")]
    public uint flags;

    [NativeTypeName("int32_t")]
    public int tone_operator;

    [NativeTypeName("int32_t")]
    public int cel_bands;

    [NativeTypeName("uint32_t")]
    public uint indirect_mode;

    [NativeTypeName("uint32_t")]
    public uint background;

    public float grade_strength;

    [NativeTypeName("uint64_t")]
    public ulong grade_look_key;

    public float bloom_threshold;

    public float bloom_knee;

    public float bloom_intensity;

    [NativeTypeName("uint32_t")]
    public uint bloom_radius;

    [NativeTypeName("float[9]")]
    public _bloom_weights_e__FixedBuffer bloom_weights;

    [NativeTypeName("uint32_t")]
    public uint reserved;

    [InlineArray(3)]
    public partial struct _key_direction_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(3)]
    public partial struct _fill_direction_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _key_color_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _fill_color_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _ambient_color_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _clear_color_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _outline_color_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(9)]
    public partial struct _bloom_weights_e__FixedBuffer
    {
        public float e0;
    }
}

internal enum khaoz_render_environment_flags
{
    KHAOZ_RENDER_ENVIRONMENT_SKY = ((int)(1U << 0)),
    KHAOZ_RENDER_ENVIRONMENT_ATMOSPHERE = ((int)(1U << 1)),
    KHAOZ_RENDER_ENVIRONMENT_STYLIZED_ANCHOR = ((int)(1U << 2)),
    KHAOZ_RENDER_ENVIRONMENT_WORLD_HORIZON = ((int)(1U << 3)),
    KHAOZ_RENDER_ENVIRONMENT_PRIMARY_DISC = ((int)(1U << 4)),
    KHAOZ_RENDER_ENVIRONMENT_OPPOSITE_PRIMARY = ((int)(1U << 5)),
    KHAOZ_RENDER_ENVIRONMENT_FUSED_TRANSFORMS = ((int)(1U << 6)),
}

internal enum khaoz_render_atmosphere_key
{
    KHAOZ_RENDER_ATMOSPHERE_KEY_NONE = 0,
    KHAOZ_RENDER_ATMOSPHERE_KEY_SUN = 1,
    KHAOZ_RENDER_ATMOSPHERE_KEY_MOON = 2,
}

internal partial struct khaoz_render_sky_disc
{
    [NativeTypeName("float[3]")]
    public _direction_e__FixedBuffer direction;

    public float radius;

    [NativeTypeName("float[4]")]
    public _color_e__FixedBuffer color;

    public float halo_strength;

    public float halo_falloff;

    [InlineArray(3)]
    public partial struct _direction_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _color_e__FixedBuffer
    {
        public float e0;
    }
}

internal partial struct khaoz_render_atmosphere_settings
{
    public float planet_radius_km;

    public float atmosphere_height_km;

    public float world_units_per_km;

    public float aerial_distance_scale;

    [NativeTypeName("float[4]")]
    public _rayleigh_e__FixedBuffer rayleigh;

    [NativeTypeName("float[4]")]
    public _mie_e__FixedBuffer mie;

    [NativeTypeName("float[4]")]
    public _ozone_e__FixedBuffer ozone;

    public float ground_albedo;

    public float haze_density;

    public float haze_scale_height;

    public float ozone_width;

    public float sun_illuminance;

    public float sun_radius;

    [NativeTypeName("float[4]")]
    public _floors_e__FixedBuffer floors;

    [NativeTypeName("float[3]")]
    public _night_tint_e__FixedBuffer night_tint;

    public float aerial_onset_distance;

    [NativeTypeName("uint32_t")]
    public uint aerial_shadow_samples;

    [InlineArray(4)]
    public partial struct _rayleigh_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _mie_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _ozone_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _floors_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(3)]
    public partial struct _night_tint_e__FixedBuffer
    {
        public float e0;
    }
}

internal partial struct khaoz_render_atmosphere_sample
{
    public float camera_height_km;

    [NativeTypeName("float[3]")]
    public _sun_direction_e__FixedBuffer sun_direction;

    [NativeTypeName("float[3]")]
    public _moon_direction_e__FixedBuffer moon_direction;

    public float moon_fraction;

    [NativeTypeName("float[3]")]
    public _tint_e__FixedBuffer tint;

    [NativeTypeName("uint32_t")]
    public uint key_source;

    public float sun_elevation_degrees;

    public float moon_elevation_degrees;

    public float key_visibility;

    [NativeTypeName("float[4]")]
    public _sun_transmission_e__FixedBuffer sun_transmission;

    [NativeTypeName("float[4]")]
    public _moon_transmission_e__FixedBuffer moon_transmission;

    [NativeTypeName("float[4]")]
    public _fog_scattering_e__FixedBuffer fog_scattering;

    [NativeTypeName("float[3]")]
    public _fog_multiple_scattering_e__FixedBuffer fog_multiple_scattering;

    [NativeTypeName("float[2]")]
    public _fog_horizon_e__FixedBuffer fog_horizon;

    [NativeTypeName("float[4]")]
    public _key_color_e__FixedBuffer key_color;

    [NativeTypeName("float[4]")]
    public _ambient_color_e__FixedBuffer ambient_color;

    [NativeTypeName("float[4]")]
    public _fill_color_e__FixedBuffer fill_color;

    [NativeTypeName("float[4]")]
    public _horizon_color_e__FixedBuffer horizon_color;

    [NativeTypeName("float[27]")]
    public _irradiance_rgb_e__FixedBuffer irradiance_rgb;

    [InlineArray(3)]
    public partial struct _sun_direction_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(3)]
    public partial struct _moon_direction_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(3)]
    public partial struct _tint_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _sun_transmission_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _moon_transmission_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _fog_scattering_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(3)]
    public partial struct _fog_multiple_scattering_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(2)]
    public partial struct _fog_horizon_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _key_color_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _ambient_color_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _fill_color_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _horizon_color_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(27)]
    public partial struct _irradiance_rgb_e__FixedBuffer
    {
        public float e0;
    }
}

internal partial struct khaoz_render_environment_settings
{
    [NativeTypeName("uint32_t")]
    public uint flags;

    [NativeTypeName("uint32_t")]
    public uint disc_count;

    [NativeTypeName("float[3]")]
    public _sky_horizon_e__FixedBuffer sky_horizon;

    [NativeTypeName("float[3]")]
    public _sky_zenith_e__FixedBuffer sky_zenith;

    [NativeTypeName("float[3]")]
    public _sky_ground_e__FixedBuffer sky_ground;

    public float horizon_softness;

    [NativeTypeName("khaoz_render_sky_disc[8]")]
    public _discs_e__FixedBuffer discs;

    public khaoz_render_atmosphere_settings atmosphere;

    public khaoz_render_atmosphere_sample sample;

    [InlineArray(3)]
    public partial struct _sky_horizon_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(3)]
    public partial struct _sky_zenith_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(3)]
    public partial struct _sky_ground_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(8)]
    public partial struct _discs_e__FixedBuffer
    {
        public khaoz_render_sky_disc e0;
    }
}

internal enum khaoz_render_water_parts
{
    KHAOZ_RENDER_WATER_PLANES = ((int)(1U << 0)),
    KHAOZ_RENDER_WATER_CLIPMAP = ((int)(1U << 1)),
    KHAOZ_RENDER_WATER_OCEAN = ((int)(1U << 2)),
    KHAOZ_RENDER_WATER_OPTICS = ((int)(1U << 3)),
    KHAOZ_RENDER_WATER_BATHYMETRY = ((int)(1U << 4)),
    KHAOZ_RENDER_WATER_COLUMN_LIGHT = ((int)(1U << 5)),
    KHAOZ_RENDER_WATER_VOLUMES = ((int)(1U << 6)),
    KHAOZ_RENDER_WATER_CAUSTICS = ((int)(1U << 7)),
    KHAOZ_RENDER_WATER_BOUNDED = ((int)(1U << 8)),
}

internal partial struct khaoz_render_water_ocean
{
    [NativeTypeName("uint64_t")]
    public ulong spectrum_key;

    public float choppiness;

    public float depth_metres;

    public float foam_gain;

    public float foam_bias;

    public float foam_dissipation;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal partial struct khaoz_render_water_settings
{
    [NativeTypeName("uint32_t")]
    public uint parts;

    [NativeTypeName("uint32_t")]
    public uint disc_count;

    [NativeTypeName("float[16]")]
    public _inverse_view_projection_e__FixedBuffer inverse_view_projection;

    [NativeTypeName("float[4]")]
    public _light_direction_e__FixedBuffer light_direction;

    [NativeTypeName("float[4]")]
    public _sky_horizon_e__FixedBuffer sky_horizon;

    [NativeTypeName("float[4]")]
    public _sky_zenith_e__FixedBuffer sky_zenith;

    [NativeTypeName("float[4]")]
    public _sky_ground_e__FixedBuffer sky_ground;

    [NativeTypeName("khaoz_render_sky_disc[8]")]
    public _discs_e__FixedBuffer discs;

    [NativeTypeName("float[4]")]
    public _ocean_focus_e__FixedBuffer ocean_focus;

    [NativeTypeName("float[4]")]
    public _ocean_rotation_cosine_e__FixedBuffer ocean_rotation_cosine;

    [NativeTypeName("float[4]")]
    public _ocean_rotation_sine_e__FixedBuffer ocean_rotation_sine;

    [NativeTypeName("float[4]")]
    public _ocean_sector_e__FixedBuffer ocean_sector;

    public float clipmap_cell_size;

    [NativeTypeName("int32_t")]
    public int clipmap_ring_cells;

    public float clipmap_geomorph_band;

    [NativeTypeName("uint32_t")]
    public uint reserved;

    public khaoz_render_water_ocean ocean;

    [InlineArray(16)]
    public partial struct _inverse_view_projection_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _light_direction_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _sky_horizon_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _sky_zenith_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _sky_ground_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(8)]
    public partial struct _discs_e__FixedBuffer
    {
        public khaoz_render_sky_disc e0;
    }

    [InlineArray(4)]
    public partial struct _ocean_focus_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _ocean_rotation_cosine_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _ocean_rotation_sine_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _ocean_sector_e__FixedBuffer
    {
        public float e0;
    }
}

internal enum khaoz_render_water_wave_source
{
    KHAOZ_RENDER_WATER_PROCEDURAL = 0,
    KHAOZ_RENDER_WATER_FFT_OCEAN = 1,
}

internal partial struct khaoz_render_water_look
{
    [NativeTypeName("float[4]")]
    public _deep_color_e__FixedBuffer deep_color;

    [NativeTypeName("float[4]")]
    public _shallow_color_e__FixedBuffer shallow_color;

    [NativeTypeName("float[4]")]
    public _horizon_color_e__FixedBuffer horizon_color;

    [NativeTypeName("float[4]")]
    public _absorption_e__FixedBuffer absorption;

    [NativeTypeName("float[4]")]
    public _foam_color_e__FixedBuffer foam_color;

    public float wave_scale;

    public float wave_speed;

    public float normal_strength;

    public float wave_warp_strength;

    public float detail_fade_distance;

    public float distant_detail_scale;

    public float shallow_depth;

    public float shore_fade_distance;

    public float glint_strength;

    public float glint_exponent;

    public float opacity;

    public float sky_reflection_strength;

    public float sky_reflection_sun_strength;

    public float glint_roughness;

    public float glint_distant_roughness;

    public float swell_amplitude;

    public float swell_wavelength;

    public float swell_direction;

    public float swell_spread;

    public float swell_steepness;

    public float swell_speed;

    [NativeTypeName("int32_t")]
    public int swell_components;

    public float swell_seed;

    public float foam_strength;

    public float foam_crest_coverage;

    public float foam_shore_width;

    public float foam_pattern_scale;

    [NativeTypeName("int32_t")]
    public int ripple_components;

    public float ripple_lacunarity;

    public float ripple_gain;

    public float ripple_seed;

    public float footprint_samples;

    public float variance_to_roughness;

    public float clipmap_band_limit_samples;

    public float shoaling_strength;

    public float shoaling_depth_scale;

    public float surf_strength;

    public float surf_band_width;

    public float surf_crest_bias;

    public float surf_trail_width;

    public float surf_amplitude_collapse;

    [NativeTypeName("uint32_t")]
    public uint wave_source;

    [NativeTypeName("float[4]")]
    public _column_extinction_e__FixedBuffer column_extinction;

    [NativeTypeName("float[4]")]
    public _column_scattering_e__FixedBuffer column_scattering;

    [NativeTypeName("float[4]")]
    public _column_albedo_e__FixedBuffer column_albedo;

    [NativeTypeName("uint32_t")]
    public uint underwater_sunlight;

    public float underwater_penumbra_per_metre;

    [NativeTypeName("uint32_t")]
    public uint underwater_caustics;

    public float caustic_strength;

    public float surf_breaker_index;

    [NativeTypeName("uint32_t")]
    public uint reserved;

    [InlineArray(4)]
    public partial struct _deep_color_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _shallow_color_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _horizon_color_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _absorption_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _foam_color_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _column_extinction_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _column_scattering_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _column_albedo_e__FixedBuffer
    {
        public float e0;
    }
}

internal partial struct khaoz_render_water_plane
{
    [NativeTypeName("float[3]")]
    public _center_e__FixedBuffer center;

    [NativeTypeName("float[2]")]
    public _half_extents_e__FixedBuffer half_extents;

    [NativeTypeName("uint32_t")]
    public uint look;

    [NativeTypeName("uint32_t")]
    public uint focus_axes;

    [NativeTypeName("uint32_t")]
    public uint clipmap_levels;

    [NativeTypeName("uint32_t")]
    public uint optics;

    public float floor_y;

    [NativeTypeName("uint32_t")]
    public uint has_floor;

    [NativeTypeName("uint32_t")]
    public uint reserved;

    [InlineArray(3)]
    public partial struct _center_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(2)]
    public partial struct _half_extents_e__FixedBuffer
    {
        public float e0;
    }
}

internal partial struct khaoz_render_water_surface
{
    [NativeTypeName("uint64_t")]
    public ulong mesh_key;

    [NativeTypeName("float[16]")]
    public _local_to_render_e__FixedBuffer local_to_render;

    [NativeTypeName("float[16]")]
    public _render_to_local_e__FixedBuffer render_to_local;

    public float surface_y;

    [NativeTypeName("uint32_t")]
    public uint look;

    [InlineArray(16)]
    public partial struct _local_to_render_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(16)]
    public partial struct _render_to_local_e__FixedBuffer
    {
        public float e0;
    }
}

internal partial struct khaoz_render_water_focus_axes
{
    [NativeTypeName("float[97]")]
    public _x_e__FixedBuffer x;

    [NativeTypeName("float[97]")]
    public _z_e__FixedBuffer z;

    [InlineArray(97)]
    public partial struct _x_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(97)]
    public partial struct _z_e__FixedBuffer
    {
        public float e0;
    }
}

internal partial struct khaoz_render_water_bathymetry
{
    [NativeTypeName("uint64_t")]
    public ulong field_key;

    [NativeTypeName("float[2]")]
    public _center_e__FixedBuffer center;

    [NativeTypeName("float[2]")]
    public _half_extents_e__FixedBuffer half_extents;

    [InlineArray(2)]
    public partial struct _center_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(2)]
    public partial struct _half_extents_e__FixedBuffer
    {
        public float e0;
    }
}

internal partial struct khaoz_render_water_optics
{
    [NativeTypeName("uint64_t")]
    public ulong field_key;

    [NativeTypeName("float[3]")]
    public _origin_e__FixedBuffer origin;

    [NativeTypeName("float[2]")]
    public _size_e__FixedBuffer size;

    [NativeTypeName("uint32_t")]
    public uint reserved;

    [InlineArray(3)]
    public partial struct _origin_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(2)]
    public partial struct _size_e__FixedBuffer
    {
        public float e0;
    }
}

internal partial struct khaoz_render_water_caustic_view
{
    [NativeTypeName("float[16]")]
    public _inverse_view_projection_e__FixedBuffer inverse_view_projection;

    [NativeTypeName("uint32_t")]
    public uint has_inverse;

    [NativeTypeName("uint32_t")]
    public uint reserved;

    [InlineArray(16)]
    public partial struct _inverse_view_projection_e__FixedBuffer
    {
        public float e0;
    }
}

internal partial struct khaoz_render_interior_cut
{
    [NativeTypeName("uint64_t")]
    public ulong field_key;

    [NativeTypeName("float[2]")]
    public _window_min_e__FixedBuffer window_min;

    public float inverse_cell_size;

    public float base_height;

    public float inverse_height_step;

    [NativeTypeName("uint32_t")]
    public uint reserved;

    [InlineArray(2)]
    public partial struct _window_min_e__FixedBuffer
    {
        public float e0;
    }
}

internal partial struct khaoz_render_foliage_uniforms
{
    [NativeTypeName("float[4]")]
    public _focus_radius_e__FixedBuffer focus_radius;

    [NativeTypeName("float[4]")]
    public _density_e__FixedBuffer density;

    [NativeTypeName("float[4]")]
    public _fade_wind_e__FixedBuffer fade_wind;

    [NativeTypeName("float[4]")]
    public _wind_time_e__FixedBuffer wind_time;

    [NativeTypeName("float[16]")]
    public _interactors_e__FixedBuffer interactors;

    [NativeTypeName("float[4]")]
    public _strengths_e__FixedBuffer strengths;

    [NativeTypeName("float[4]")]
    public _wind_fade_e__FixedBuffer wind_fade;

    [NativeTypeName("float[4]")]
    public _agitation_e__FixedBuffer agitation;

    [NativeTypeName("float[4]")]
    public _previous_focus_e__FixedBuffer previous_focus;

    [NativeTypeName("float[16]")]
    public _previous_interactors_e__FixedBuffer previous_interactors;

    [NativeTypeName("float[4]")]
    public _previous_strengths_e__FixedBuffer previous_strengths;

    [NativeTypeName("float[4]")]
    public _previous_agitation_e__FixedBuffer previous_agitation;

    [InlineArray(4)]
    public partial struct _focus_radius_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _density_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _fade_wind_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _wind_time_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(16)]
    public partial struct _interactors_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _strengths_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _wind_fade_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _agitation_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _previous_focus_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(16)]
    public partial struct _previous_interactors_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _previous_strengths_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _previous_agitation_e__FixedBuffer
    {
        public float e0;
    }
}

internal enum khaoz_render_foliage_flags
{
    KHAOZ_RENDER_FOLIAGE_ANCHORED = ((int)(1U << 0)),
    KHAOZ_RENDER_FOLIAGE_UNCULLED = ((int)(1U << 1)),
}

internal partial struct khaoz_render_foliage_draw
{
    [NativeTypeName("uint64_t")]
    public ulong batch_key;

    [NativeTypeName("uint32_t")]
    public uint patch;

    [NativeTypeName("uint32_t")]
    public uint instance_count;

    [NativeTypeName("uint32_t")]
    public uint uniform_slot;

    [NativeTypeName("uint32_t")]
    public uint flags;

    [NativeTypeName("float[3]")]
    public _bounds_min_e__FixedBuffer bounds_min;

    [NativeTypeName("float[3]")]
    public _bounds_max_e__FixedBuffer bounds_max;

    public float cull_radius;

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
}

internal partial struct khaoz_render_silhouette
{
    [NativeTypeName("uint64_t")]
    public ulong mesh_key;

    [NativeTypeName("float[16]")]
    public _transform_e__FixedBuffer transform;

    [NativeTypeName("float[4]")]
    public _color_e__FixedBuffer color;

    public float width;

    [NativeTypeName("uint32_t")]
    public uint flags;

    [InlineArray(16)]
    public partial struct _transform_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _color_e__FixedBuffer
    {
        public float e0;
    }
}

internal enum khaoz_render_outline_occlusion
{
    KHAOZ_RENDER_OUTLINE_SCENE_DEPTH = 0,
    KHAOZ_RENDER_OUTLINE_NOT_OCCLUDED = 1,
}

internal enum khaoz_render_outline_part_kind
{
    KHAOZ_RENDER_OUTLINE_RIGID = 0,
    KHAOZ_RENDER_OUTLINE_SKINNED = 1,
}

internal partial struct khaoz_render_outline_group
{
    [NativeTypeName("float[4]")]
    public _color_e__FixedBuffer color;

    public float width;

    [NativeTypeName("uint32_t")]
    public uint occlusion;

    [NativeTypeName("uint32_t")]
    public uint first_part;

    [NativeTypeName("uint32_t")]
    public uint part_count;

    public float internal_to_display_log2;

    [NativeTypeName("uint32_t")]
    public uint reserved;

    [InlineArray(4)]
    public partial struct _color_e__FixedBuffer
    {
        public float e0;
    }
}

internal partial struct khaoz_render_outline_part
{
    [NativeTypeName("uint64_t")]
    public ulong mesh_key;

    [NativeTypeName("int64_t")]
    public long anchor_x;

    [NativeTypeName("int64_t")]
    public long anchor_y;

    [NativeTypeName("int64_t")]
    public long anchor_z;

    [NativeTypeName("float[16]")]
    public _transform_e__FixedBuffer transform;

    public float dissolve;

    public float dissolve_complement;

    [NativeTypeName("uint32_t")]
    public uint kind;

    [NativeTypeName("uint32_t")]
    public uint flags;

    [NativeTypeName("uint32_t")]
    public uint first_bone;

    [NativeTypeName("uint32_t")]
    public uint bone_count;

    [InlineArray(16)]
    public partial struct _transform_e__FixedBuffer
    {
        public float e0;
    }
}

internal enum khaoz_render_quality_flags
{
    KHAOZ_RENDER_QUALITY_FXAA = ((int)(1U << 0)),
    KHAOZ_RENDER_QUALITY_MIP_DOWNSAMPLE = ((int)(1U << 1)),
    KHAOZ_RENDER_QUALITY_MOTION = ((int)(1U << 2)),
    KHAOZ_RENDER_QUALITY_TEMPORAL_RESOLVE = ((int)(1U << 3)),
    KHAOZ_RENDER_QUALITY_MOTION_VISIBILITY = ((int)(1U << 4)),
}

internal partial struct khaoz_render_quality_settings
{
    [NativeTypeName("uint32_t")]
    public uint render_scale;

    [NativeTypeName("uint32_t")]
    public uint pixelated;

    [NativeTypeName("uint32_t")]
    public uint sample_count;

    [NativeTypeName("uint32_t")]
    public uint flags;
}

internal enum khaoz_render_debug_view
{
    KHAOZ_RENDER_DEBUG_MOTION_VECTORS = 1,
    KHAOZ_RENDER_DEBUG_HISTORY = 2,
    KHAOZ_RENDER_DEBUG_DISOCCLUSION = 3,
    KHAOZ_RENDER_DEBUG_REACTIVE = 4,
    KHAOZ_RENDER_DEBUG_SHIMMER = 5,
}

internal enum khaoz_render_history_detail
{
    KHAOZ_RENDER_HISTORY_DISPLAY = 0,
    KHAOZ_RENDER_HISTORY_FINE = 1,
}

internal enum khaoz_render_history_fallback
{
    KHAOZ_RENDER_HISTORY_FALLBACK_NONE = 0,
    KHAOZ_RENDER_HISTORY_FALLBACK_NO_RESOLVE = 1,
    KHAOZ_RENDER_HISTORY_FALLBACK_COLOR_ATTACHMENTS = 2,
    KHAOZ_RENDER_HISTORY_FALLBACK_PIXEL_BUDGET = 3,
    KHAOZ_RENDER_HISTORY_FALLBACK_TEXTURE_SIZE = 4,
    KHAOZ_RENDER_HISTORY_FALLBACK_CREATION_FAILED = 5,
}

internal partial struct khaoz_render_debug_settings
{
    [NativeTypeName("uint32_t")]
    public uint mode;
}

internal enum khaoz_render_temporal_reset
{
    KHAOZ_RENDER_RESET_NONE = 0,
    KHAOZ_RENDER_RESET_FIRST_FRAME = 1,
    KHAOZ_RENDER_RESET_RESIZE = 2,
    KHAOZ_RENDER_RESET_RENDER_SCALE = 3,
    KHAOZ_RENDER_RESET_ANTI_ALIASING = 4,
    KHAOZ_RENDER_RESET_CUT_REQUESTED = 5,
    KHAOZ_RENDER_RESET_CUT_DETECTED = 6,
    KHAOZ_RENDER_RESET_DEVICE = 7,
    KHAOZ_RENDER_RESET_DETAIL = 8,
    KHAOZ_RENDER_RESET_AMBIENT_OCCLUSION = 9,
}

internal partial struct khaoz_render_temporal_settings
{
    [NativeTypeName("uint32_t")]
    public uint active_at_begin;

    [NativeTypeName("uint32_t")]
    public uint aa_mode;

    public float ssaa_factor;

    public float viewport_scale;

    public float upscale_ratio;

    public float display_over_internal;

    public float cut_distance;

    [NativeTypeName("uint32_t")]
    public uint turn_cut;

    [NativeTypeName("uint32_t")]
    public uint preset;

    [NativeTypeName("uint32_t")]
    public uint history_detail;

    public float ao_radius;

    public float ao_strength;

    [NativeTypeName("uint32_t")]
    public uint fused_transforms;

    [NativeTypeName("uint32_t")]
    public uint detail_fallback;
}

internal partial struct khaoz_render_temporal_diagnostics
{
    [NativeTypeName("int64_t")]
    public long frame_index;

    [NativeTypeName("int64_t")]
    public long resolve_index;

    [NativeTypeName("uint32_t")]
    public uint phase;

    [NativeTypeName("uint32_t")]
    public uint phase_count;

    public float jitter_x;

    public float jitter_y;

    [NativeTypeName("uint32_t")]
    public uint keyed_rigid;

    [NativeTypeName("uint32_t")]
    public uint collisions;

    [NativeTypeName("uint32_t")]
    public uint history_valid;

    [NativeTypeName("uint32_t")]
    public uint last_reset;

    [NativeTypeName("int32_t")]
    public int internal_width;

    [NativeTypeName("int32_t")]
    public int internal_height;

    [NativeTypeName("int32_t")]
    public int display_width;

    [NativeTypeName("int32_t")]
    public int display_height;

    [NativeTypeName("uint32_t")]
    public uint preset;

    [NativeTypeName("uint32_t")]
    public uint history_detail;

    [NativeTypeName("uint32_t")]
    public uint detail_fallback;

    [NativeTypeName("uint32_t")]
    public uint debug_mode;

    [NativeTypeName("uint32_t")]
    public uint aa_mode;

    [NativeTypeName("uint32_t")]
    public uint active;

    [NativeTypeName("uint32_t")]
    public uint read_index;

    [NativeTypeName("uint32_t")]
    public uint write_index;

    [NativeTypeName("uint32_t")]
    public uint generation;

    [NativeTypeName("uint32_t")]
    public uint allocated;

    [NativeTypeName("uint32_t")]
    public uint motion_upload_bytes;

    [NativeTypeName("uint32_t")]
    public uint lit_visibility;

    [NativeTypeName("uint32_t")]
    public uint keyed_skinned;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal enum khaoz_render_temporal_entry
{
    KHAOZ_RENDER_TEMPORAL_ENTRY_NONE = 0,
    KHAOZ_RENDER_TEMPORAL_ENTRY_FUSED = 1,
    KHAOZ_RENDER_TEMPORAL_ENTRY_SPLIT = 2,
}

internal partial struct khaoz_render_temporal_resolve_settings
{
    [NativeTypeName("uint32_t")]
    public uint entry;

    public float sharpness;

    public float mip_bias;

    public float mip_scale;

    public float camera_travel;

    [NativeTypeName("uint32_t")]
    public uint counts_requested;

    [NativeTypeName("uint32_t")]
    public uint internal_bloom;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal partial struct khaoz_render_temporal_resolve_diagnostics
{
    [NativeTypeName("int64_t")]
    public long frame_index;

    [NativeTypeName("uint32_t")]
    public uint entry;

    [NativeTypeName("uint32_t")]
    public uint history_valid;

    [NativeTypeName("uint32_t")]
    public uint history_readable;

    [NativeTypeName("uint32_t")]
    public uint certified;

    [NativeTypeName("uint32_t")]
    public uint upscaled;

    [NativeTypeName("uint32_t")]
    public uint sharpened;

    [NativeTypeName("uint32_t")]
    public uint history_detail;

    [NativeTypeName("uint32_t")]
    public uint detail_fallback;

    [NativeTypeName("uint32_t")]
    public uint visibility_fully_lit;

    [NativeTypeName("uint32_t")]
    public uint visibility_ready;

    [NativeTypeName("float[2]")]
    public _previous_jitter_e__FixedBuffer previous_jitter;

    [InlineArray(2)]
    public partial struct _previous_jitter_e__FixedBuffer
    {
        public float e0;
    }
}

internal partial struct khaoz_render_required_features
{
    [NativeTypeName("uint64_t")]
    public ulong bits;
}

internal partial struct khaoz_render_effect_settings
{
    [NativeTypeName("float[3]")]
    public _camera_forward_e__FixedBuffer camera_forward;

    [NativeTypeName("uint32_t")]
    public uint billboard_basis_valid;

    [NativeTypeName("float[3]")]
    public _billboard_right_e__FixedBuffer billboard_right;

    [NativeTypeName("uint32_t")]
    public uint reserved0;

    [NativeTypeName("float[3]")]
    public _billboard_up_e__FixedBuffer billboard_up;

    [NativeTypeName("uint32_t")]
    public uint reserved1;

    [NativeTypeName("float[4]")]
    public _particle_right_e__FixedBuffer particle_right;

    [NativeTypeName("float[4]")]
    public _particle_up_e__FixedBuffer particle_up;

    [NativeTypeName("float[16]")]
    public _particle_inverse_raster_e__FixedBuffer particle_inverse_raster;

    public float particle_soft_fade;

    [NativeTypeName("uint32_t")]
    public uint particle_full_quality;

    [NativeTypeName("uint32_t[2]")]
    public _particle_reserved_e__FixedBuffer particle_reserved;

    [InlineArray(3)]
    public partial struct _camera_forward_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(3)]
    public partial struct _billboard_right_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(3)]
    public partial struct _billboard_up_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _particle_right_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _particle_up_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(16)]
    public partial struct _particle_inverse_raster_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(2)]
    public partial struct _particle_reserved_e__FixedBuffer
    {
        public uint e0;
    }
}

internal partial struct khaoz_render_display_billboard
{
    [NativeTypeName("float[3]")]
    public _center_e__FixedBuffer center;

    public float size;

    [NativeTypeName("float[4]")]
    public _color_e__FixedBuffer color;

    [NativeTypeName("uint32_t")]
    public uint additive;

    [NativeTypeName("uint32_t[3]")]
    public _reserved_e__FixedBuffer reserved;

    [InlineArray(3)]
    public partial struct _center_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _color_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(3)]
    public partial struct _reserved_e__FixedBuffer
    {
        public uint e0;
    }
}

internal partial struct khaoz_render_beam
{
    [NativeTypeName("float[3]")]
    public _a_e__FixedBuffer a;

    public float width;

    [NativeTypeName("float[3]")]
    public _b_e__FixedBuffer b;

    [NativeTypeName("uint32_t")]
    public uint reserved;

    [NativeTypeName("float[4]")]
    public _core_e__FixedBuffer core;

    [NativeTypeName("float[4]")]
    public _glow_e__FixedBuffer glow;

    [NativeTypeName("float[4]")]
    public _shape_e__FixedBuffer shape;

    [NativeTypeName("float[4]")]
    public _animation_e__FixedBuffer animation;

    [InlineArray(3)]
    public partial struct _a_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(3)]
    public partial struct _b_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _core_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _glow_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _shape_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _animation_e__FixedBuffer
    {
        public float e0;
    }
}

internal partial struct khaoz_render_trail_style
{
    [NativeTypeName("float[4]")]
    public _color_e__FixedBuffer color;

    public float soft_edge;

    [NativeTypeName("uint32_t")]
    public uint first_sample;

    [NativeTypeName("uint32_t")]
    public uint sample_count;

    [NativeTypeName("uint32_t")]
    public uint additive;

    [InlineArray(4)]
    public partial struct _color_e__FixedBuffer
    {
        public float e0;
    }
}

internal partial struct khaoz_render_trail_sample
{
    [NativeTypeName("float[3]")]
    public _position_e__FixedBuffer position;

    public float half_width;

    [NativeTypeName("float[3]")]
    public _facing_e__FixedBuffer facing;

    public float alpha;

    [InlineArray(3)]
    public partial struct _position_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(3)]
    public partial struct _facing_e__FixedBuffer
    {
        public float e0;
    }
}

internal partial struct khaoz_render_textured_billboard
{
    [NativeTypeName("float[3]")]
    public _center_e__FixedBuffer center;

    public float size;

    [NativeTypeName("float[4]")]
    public _source_uv_e__FixedBuffer source_uv;

    [NativeTypeName("float[4]")]
    public _color_e__FixedBuffer color;

    [NativeTypeName("uint32_t")]
    public uint texture_key;

    [NativeTypeName("uint32_t")]
    public uint additive;

    [NativeTypeName("uint32_t[2]")]
    public _reserved_e__FixedBuffer reserved;

    [InlineArray(3)]
    public partial struct _center_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _source_uv_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _color_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(2)]
    public partial struct _reserved_e__FixedBuffer
    {
        public uint e0;
    }
}

internal partial struct khaoz_render_textured_billboard_run
{
    [NativeTypeName("uint32_t")]
    public uint texture_key;

    [NativeTypeName("uint32_t")]
    public uint additive;

    [NativeTypeName("uint32_t")]
    public uint first_vertex;

    [NativeTypeName("uint32_t")]
    public uint vertex_count;
}

internal enum khaoz_render_particle_flags
{
    KHAOZ_RENDER_PARTICLE_ADDITIVE = 1,
    KHAOZ_RENDER_PARTICLE_LOOP = 2,
    KHAOZ_RENDER_PARTICLE_FLIP_U = 4,
    KHAOZ_RENDER_PARTICLE_FLIP_V = 8,
}

internal partial struct khaoz_render_particle
{
    [NativeTypeName("float[3]")]
    public _center_e__FixedBuffer center;

    public float size;

    [NativeTypeName("float[3]")]
    public _velocity_e__FixedBuffer velocity;

    public float rotation;

    [NativeTypeName("float[4]")]
    public _color_e__FixedBuffer color;

    [NativeTypeName("float[4]")]
    public _shape_e__FixedBuffer shape;

    public float stretch;

    public float soft_fade_scale;

    public float frame;

    public float motion_strength;

    [NativeTypeName("uint64_t")]
    public ulong atlas_key;

    [NativeTypeName("uint64_t")]
    public ulong motion_key;

    [NativeTypeName("uint32_t")]
    public uint columns;

    [NativeTypeName("uint32_t")]
    public uint rows;

    [NativeTypeName("uint32_t")]
    public uint flags;

    public float orientation;

    [InlineArray(3)]
    public partial struct _center_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(3)]
    public partial struct _velocity_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _color_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _shape_e__FixedBuffer
    {
        public float e0;
    }
}

internal partial struct khaoz_render_particle_run
{
    [NativeTypeName("uint32_t")]
    public uint atlas_key;

    [NativeTypeName("uint32_t")]
    public uint motion_key;

    [NativeTypeName("uint32_t")]
    public uint first_instance;

    [NativeTypeName("uint32_t")]
    public uint instance_count;
}

internal partial struct khaoz_render_overlay_mesh
{
    [NativeTypeName("uint64_t")]
    public ulong mesh_key;

    [NativeTypeName("float[16]")]
    public _world_e__FixedBuffer world;

    [InlineArray(16)]
    public partial struct _world_e__FixedBuffer
    {
        public float e0;
    }
}

internal partial struct khaoz_render_line_vertex
{
    [NativeTypeName("float[3]")]
    public _position_e__FixedBuffer position;

    [NativeTypeName("float[4]")]
    public _color_e__FixedBuffer color;

    [InlineArray(3)]
    public partial struct _position_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _color_e__FixedBuffer
    {
        public float e0;
    }
}

internal enum khaoz_render_image_kind
{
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
    KHAOZ_RENDER_IMAGE_RIGID_MATERIALS = 20,
    KHAOZ_RENDER_IMAGE_DISTORTION_FRAME = 21,
    KHAOZ_RENDER_IMAGE_DISTORTION_INSTANCES = 22,
    KHAOZ_RENDER_IMAGE_DISTORTION_APPLY = 23,
    KHAOZ_RENDER_IMAGE_TRANSITION_SOLID = 24,
    KHAOZ_RENDER_IMAGE_TRANSITION_CROSSFADE = 25,
    KHAOZ_RENDER_IMAGE_MOTION_FRAME = 26,
    KHAOZ_RENDER_IMAGE_MOTION_SLOTS = 27,
    KHAOZ_RENDER_IMAGE_MOTION_TRANSFORMS = 28,
    KHAOZ_RENDER_IMAGE_DECAL_FRAME = 29,
    KHAOZ_RENDER_IMAGE_BLOB_DECAL_INSTANCES = 30,
    KHAOZ_RENDER_IMAGE_GROUND_DECAL_INSTANCES = 31,
    KHAOZ_RENDER_IMAGE_AMBIENT_OCCLUSION = 32,
    KHAOZ_RENDER_IMAGE_TEMPORAL_RESOLVE = 33,
    KHAOZ_RENDER_IMAGE_TEMPORAL_DEPTH_STORE = 34,
    KHAOZ_RENDER_IMAGE_SHARPEN = 35,
    KHAOZ_RENDER_IMAGE_SKINNED_HEADERS = 36,
    KHAOZ_RENDER_IMAGE_DEFORMED_VERTICES = 37,
    KHAOZ_RENDER_IMAGE_DEFORMED_INSTANCES = 38,
    KHAOZ_RENDER_IMAGE_WATER_SLOTS = 39,
    KHAOZ_RENDER_IMAGE_WATER_QUADS = 40,
    KHAOZ_RENDER_IMAGE_WATER_GRIDS = 41,
    KHAOZ_RENDER_IMAGE_WATER_VOLUMES = 42,
    KHAOZ_RENDER_IMAGE_SILHOUETTES = 43,
    KHAOZ_RENDER_IMAGE_OUTLINE_PARTS = 44,
    KHAOZ_RENDER_IMAGE_OUTLINE_COMPOSITES = 45,
    KHAOZ_RENDER_IMAGE_OUTLINE_PALETTES = 46,
    KHAOZ_RENDER_IMAGE_WATER_CAUSTIC_SLOTS = 47,
    KHAOZ_RENDER_IMAGE_WATER_CAUSTIC_INSTANCES = 48,
    KHAOZ_RENDER_IMAGE_OUTLINE_VERTICES = 49,
    KHAOZ_RENDER_IMAGE_WATER_SURFACE_TRANSFORMS = 50,
    KHAOZ_RENDER_IMAGE_DISPLAY_FILLS = 60,
    KHAOZ_RENDER_IMAGE_DEPTH_LINES = 61,
    KHAOZ_RENDER_IMAGE_DISPLAY_BILLBOARDS = 62,
    KHAOZ_RENDER_IMAGE_BEAMS = 63,
    KHAOZ_RENDER_IMAGE_TRAILS = 64,
    KHAOZ_RENDER_IMAGE_OVERLAY_MESHES = 65,
    KHAOZ_RENDER_IMAGE_TEXTURED_BILLBOARDS = 66,
    KHAOZ_RENDER_IMAGE_TEXTURED_BILLBOARD_RUNS = 67,
    KHAOZ_RENDER_IMAGE_PARTICLE_INSTANCES = 68,
    KHAOZ_RENDER_IMAGE_PARTICLE_FRAME = 69,
    KHAOZ_RENDER_IMAGE_PARTICLE_RUNS = 70,
    KHAOZ_RENDER_IMAGE_FOLIAGE_SLOTS = 88,
    KHAOZ_RENDER_IMAGE_FOLIAGE_DRAWS = 89,
}

internal enum khaoz_render_diagnostic_kind
{
    KHAOZ_RENDER_DIAGNOSTIC_DIRECTIONAL_SHADOW = 1,
    KHAOZ_RENDER_DIAGNOSTIC_CASCADE_DEPTH_IMAGE = 2,
    KHAOZ_RENDER_DIAGNOSTIC_CASCADE_RECEIVER_TAIL = 3,
    KHAOZ_RENDER_DIAGNOSTIC_SCENE_RASTER_SAMPLES = 4,
    KHAOZ_RENDER_DIAGNOSTIC_POINT_CLUSTERS = 5,
    KHAOZ_RENDER_DIAGNOSTIC_COLOR_GRADE_FAILURE = 6,
    KHAOZ_RENDER_DIAGNOSTIC_POINT_SHADOW = 7,
    KHAOZ_RENDER_DIAGNOSTIC_POINT_SHADOW_FACES = 8,
    KHAOZ_RENDER_DIAGNOSTIC_POINT_SHADOW_RECEIVERS = 9,
    KHAOZ_RENDER_DIAGNOSTIC_POINT_SHADOW_LIGHTS = 10,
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
    KHAOZ_RENDER_DIAGNOSTIC_WATER_CLIPMAP_REBUILDS = 21,
    KHAOZ_RENDER_DIAGNOSTIC_WATER_CLIPMAP_VERTICES = 22,
    KHAOZ_RENDER_DIAGNOSTIC_WATER_CLIPMAP_INDICES = 23,
    KHAOZ_RENDER_DIAGNOSTIC_WATER_COLUMN = 24,
    KHAOZ_RENDER_DIAGNOSTIC_CASCADE_SKIN_SLOTS = 25,
    KHAOZ_RENDER_DIAGNOSTIC_POINT_SKIN_SLOTS = 26,
    KHAOZ_RENDER_DIAGNOSTIC_CASCADE_ATLAS = 27,
    KHAOZ_RENDER_DIAGNOSTIC_PREVIOUS_SKIN_PALETTES = 28,
    KHAOZ_RENDER_DIAGNOSTIC_PREVIOUS_SKIN_POSITIONS = 29,
    KHAOZ_RENDER_DIAGNOSTIC_MOTION_TARGET = 30,
    KHAOZ_RENDER_DIAGNOSTIC_OUTLINE_COVERAGE = 31,
    KHAOZ_RENDER_DIAGNOSTIC_WATER_VOLUMES = 32,
    KHAOZ_RENDER_DIAGNOSTIC_WATER_CAUSTICS = 33,
    KHAOZ_RENDER_DIAGNOSTIC_WATER_CAUSTIC_FIELD = 34,
    KHAOZ_RENDER_DIAGNOSTIC_WATER_CAUSTIC_MAP = 35,
    KHAOZ_RENDER_DIAGNOSTIC_WATER_OCEAN_MAP = 36,
    KHAOZ_RENDER_DIAGNOSTIC_WATER_OCEAN_FOAM = 37,
    KHAOZ_RENDER_DIAGNOSTIC_OUTLINE_VISIBLE = 38,
    KHAOZ_RENDER_DIAGNOSTIC_OUTLINE_VISIBLE_DEPTH = 39,
    KHAOZ_RENDER_DIAGNOSTIC_GROUND_DRAWS = 64,
    KHAOZ_RENDER_DIAGNOSTIC_SCENE_COLOR = 65,
    KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE = 68,
    KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_SLOTS = 69,
    KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_CALLS = 70,
    KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_SHADOW = 71,
    KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_CASCADE_SLOTS = 72,
    KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_CASCADE_CALLS = 73,
    KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_POINT_INSTANCES = 74,
    KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_POINT_RUNS = 75,
    KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_ANCHORS = 76,
}

internal partial struct khaoz_render_ground_draw
{
    [NativeTypeName("uint64_t")]
    public ulong mesh_key;

    [NativeTypeName("uint64_t")]
    public ulong material_key;

    [NativeTypeName("uint32_t")]
    public uint program;

    [NativeTypeName("uint32_t")]
    public uint instance_count;
}

internal partial struct khaoz_render_foliage_stats
{
    [NativeTypeName("uint32_t")]
    public uint patch_count;

    [NativeTypeName("uint32_t")]
    public uint uniform_upload_bytes;

    [NativeTypeName("uint64_t")]
    public ulong instance_count;

    [NativeTypeName("uint64_t")]
    public ulong instance_upload_bytes;

    [NativeTypeName("uint64_t")]
    public ulong triangle_count;

    [NativeTypeName("uint32_t")]
    public uint reads_history;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal partial struct khaoz_render_foliage_call
{
    [NativeTypeName("uint64_t")]
    public ulong batch_key;

    [NativeTypeName("uint32_t")]
    public uint patch;

    [NativeTypeName("uint32_t")]
    public uint first_instance;

    [NativeTypeName("uint32_t")]
    public uint instance_count;

    [NativeTypeName("uint32_t")]
    public uint index_count;

    [NativeTypeName("uint32_t")]
    public uint slot_offset;

    [NativeTypeName("uint32_t")]
    public uint opaque;
}

internal partial struct khaoz_render_foliage_shadow_stats
{
    [NativeTypeName("uint32_t[4]")]
    public _cascade_draw_counts_e__FixedBuffer cascade_draw_counts;

    [NativeTypeName("uint64_t")]
    public ulong cascade_instance_count;

    [NativeTypeName("uint64_t")]
    public ulong cascade_triangle_count;

    [NativeTypeName("uint64_t")]
    public ulong point_upload_bytes;

    [NativeTypeName("uint32_t")]
    public uint point_draw_count;

    [NativeTypeName("uint32_t")]
    public uint caster_count;

    [InlineArray(4)]
    public partial struct _cascade_draw_counts_e__FixedBuffer
    {
        public uint e0;
    }
}

internal partial struct khaoz_render_foliage_point_run
{
    [NativeTypeName("uint64_t")]
    public ulong batch_key;

    [NativeTypeName("uint64_t")]
    public ulong mesh_key;

    [NativeTypeName("uint32_t")]
    public uint light;

    [NativeTypeName("uint32_t")]
    public uint first_instance;

    [NativeTypeName("uint32_t")]
    public uint instance_count;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal enum khaoz_render_water_column_path
{
    KHAOZ_RENDER_WATER_COLUMN_MSAA_RESOLVE = 1,
    KHAOZ_RENDER_WATER_COLUMN_SINGLE_SAMPLE_COPY = 2,
}

internal partial struct khaoz_render_water_column
{
    [NativeTypeName("uint32_t")]
    public uint planes;

    [NativeTypeName("uint32_t")]
    public uint path;
}

internal partial struct khaoz_render_water_volumes
{
    [NativeTypeName("uint32_t")]
    public uint record_count;

    [NativeTypeName("uint32_t")]
    public uint dropped_record_count;

    [NativeTypeName("uint32_t")]
    public uint reference_count;

    [NativeTypeName("uint32_t")]
    public uint overflowed_cluster_count;
}

internal partial struct khaoz_render_water_caustics
{
    [NativeTypeName("uint32_t")]
    public uint opted_in_planes;

    [NativeTypeName("uint32_t")]
    public uint drawn_planes;

    [NativeTypeName("uint32_t")]
    public uint ocean_planes;

    [NativeTypeName("uint32_t")]
    public uint overflow_planes;

    [NativeTypeName("uint32_t")]
    public uint layers;

    [NativeTypeName("uint32_t")]
    public uint reserved;

    [NativeTypeName("float[4]")]
    public _receiver_window_e__FixedBuffer receiver_window;

    [InlineArray(4)]
    public partial struct _receiver_window_e__FixedBuffer
    {
        public float e0;
    }
}

internal partial struct khaoz_render_atmosphere_counts
{
    [NativeTypeName("uint32_t")]
    public uint static_builds;

    [NativeTypeName("uint32_t")]
    public uint sky_view_draws;
}

internal partial struct khaoz_render_temporal_counts
{
    [NativeTypeName("int64_t")]
    public long frame_index;

    [NativeTypeName("uint32_t")]
    public uint disoccluded_samples;

    [NativeTypeName("uint32_t")]
    public uint reactive_samples;

    [NativeTypeName("uint32_t")]
    public uint clipped_samples;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal partial struct khaoz_render_prepare_results
{
    [NativeTypeName("uint32_t")]
    public uint block_count;

    [NativeTypeName("uint32_t")]
    public uint rigid_instance_count;

    [NativeTypeName("uint32_t")]
    public uint drawn_skinned_count;

    [NativeTypeName("uint32_t")]
    public uint culled_skinned_count;
}

internal partial struct khaoz_render_grade_failure
{
    [NativeTypeName("khaoz_status")]
    public int status;

    [NativeTypeName("uint32_t")]
    public uint reason;

    [NativeTypeName("uint32_t")]
    public uint gpu_reason;
}

internal partial struct khaoz_render_ambient_occlusion_failure
{
    [NativeTypeName("khaoz_status")]
    public int status;

    [NativeTypeName("uint32_t")]
    public uint reason;

    [NativeTypeName("uint32_t")]
    public uint gpu_reason;
}

internal partial struct khaoz_render_history_detail_failure
{
    [NativeTypeName("khaoz_status")]
    public int status;

    [NativeTypeName("uint32_t")]
    public uint reason;

    [NativeTypeName("uint32_t")]
    public uint gpu_reason;
}

internal enum khaoz_render_record_flags
{
    KHAOZ_RENDER_RECORD_MEASURE_PASS_TIMINGS = ((int)(1U)),
}

internal partial struct khaoz_render_pass_timings
{
    [NativeTypeName("uint64_t")]
    public ulong shadow_depth_ns;

    [NativeTypeName("uint64_t")]
    public ulong model_ns;

    [NativeTypeName("uint64_t")]
    public ulong transparents_ns;

    [NativeTypeName("uint64_t")]
    public ulong post_ns;
}

internal partial struct khaoz_render_record_results
{
    [NativeTypeName("uint32_t")]
    public uint recorded_pass_count;

    [NativeTypeName("uint32_t")]
    public uint recorded_draw_count;

    [NativeTypeName("uint32_t")]
    public uint scene_draw_count;

    [NativeTypeName("uint32_t")]
    public uint drawn_rigid_instance_count;

    [NativeTypeName("uint32_t")]
    public uint visible_rigid_instance_count;

    [NativeTypeName("uint32_t")]
    public uint culled_rigid_instance_count;

    [NativeTypeName("uint32_t")]
    public uint shadow_only_rigid_instance_count;

    [NativeTypeName("uint32_t")]
    public uint rigid_instance_upload_bytes;

    [NativeTypeName("uint64_t")]
    public ulong rigid_triangle_count;

    [NativeTypeName("uint64_t")]
    public ulong skinned_triangle_count;

    [NativeTypeName("uint32_t")]
    public uint drawn_skinned_instance_count;

    [NativeTypeName("uint32_t")]
    public uint skinned_upload_bytes;

    [NativeTypeName("uint64_t")]
    public ulong skinned_stream_upload_bytes;

    public khaoz_render_pass_timings pass_timings;
}

internal enum khaoz_render_program_options
{
    KHAOZ_RENDER_PROGRAM_EAGER = ((int)(1U)),
}

internal unsafe partial struct khaoz_render_program_key
{
    [NativeTypeName("const char *")]
    public sbyte* id;

    [NativeTypeName("const char *")]
    public sbyte* variant;

    [NativeTypeName("uint32_t")]
    public uint id_bytes;

    [NativeTypeName("uint32_t")]
    public uint variant_bytes;
}

internal unsafe partial struct khaoz_render_program_record
{
    public khaoz_render_program_key key;

    [NativeTypeName("const khaoz_gpu_shader_payload *")]
    public khaoz_gpu_shader_payload* vertex;

    [NativeTypeName("const khaoz_gpu_shader_payload *")]
    public khaoz_gpu_shader_payload* fragment;

    [NativeTypeName("const khaoz_gpu_shader_payload *")]
    public khaoz_gpu_shader_payload* compute;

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

internal unsafe partial struct khaoz_render_program_table
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("const khaoz_render_program_record *")]
    public khaoz_render_program_record* programs;

    [NativeTypeName("uint32_t")]
    public uint program_count;

    [NativeTypeName("uint32_t")]
    public uint payload_kind;

    [NativeTypeName("uint32_t")]
    public uint options;
}

internal partial struct khaoz_render_refusal
{
    [NativeTypeName("uint32_t")]
    public uint reason;

    [NativeTypeName("uint32_t")]
    public uint descriptor_value;

    [NativeTypeName("khaoz_gpu_handle")]
    public ulong device;

    [NativeTypeName("khaoz_renderer_token")]
    public ulong renderer;

    [NativeTypeName("uint32_t")]
    public uint block_index;

    [NativeTypeName("uint32_t")]
    public uint block_kind;

    [NativeTypeName("uint64_t")]
    public ulong expected;

    [NativeTypeName("uint64_t")]
    public ulong actual;

    [NativeTypeName("uint32_t")]
    public uint feature;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal partial struct khaoz_render_program_refusal
{
    public khaoz_render_refusal render;

    public khaoz_render_program_key program_key;

    [NativeTypeName("uint32_t")]
    public uint program_index;

    [NativeTypeName("int32_t")]
    public int gpu_status;

    public khaoz_gpu_refusal gpu_refusal;
}

internal partial struct khaoz_render_program_result
{
    [NativeTypeName("khaoz_render_resource_token")]
    public ulong program;

    public khaoz_render_program_refusal refusal;
}

internal static unsafe partial class KhaozNative
{
    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_render_renderer_create([NativeTypeName("const khaoz_render_renderer_desc *")] khaoz_render_renderer_desc* desc, [NativeTypeName("khaoz_renderer_token *")] ulong* renderer, khaoz_render_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_render_renderer_destroy([NativeTypeName("khaoz_renderer_token")] ulong renderer, khaoz_render_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_render_programs_register([NativeTypeName("khaoz_renderer_token")] ulong renderer, [NativeTypeName("const khaoz_render_program_table *")] khaoz_render_program_table* table, khaoz_render_program_result* results, [NativeTypeName("uint32_t")] uint result_count, khaoz_render_program_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_render_program_resolve([NativeTypeName("khaoz_renderer_token")] ulong renderer, [NativeTypeName("const khaoz_render_program_key *")] khaoz_render_program_key* key, [NativeTypeName("khaoz_render_resource_token *")] ulong* program, khaoz_render_program_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_render_prepare([NativeTypeName("khaoz_renderer_token")] ulong renderer, [NativeTypeName("const void *")] void* packet, [NativeTypeName("uint32_t")] uint packet_size, khaoz_render_prepare_results* results, khaoz_render_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_render_packet_digest([NativeTypeName("const void *")] void* packet, [NativeTypeName("uint32_t")] uint packet_size, [NativeTypeName("uint64_t *")] ulong* digest, khaoz_render_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_render_copy_packed_image([NativeTypeName("khaoz_renderer_token")] ulong renderer, void* destination, [NativeTypeName("uint32_t")] uint capacity, [NativeTypeName("uint32_t *")] uint* size, [NativeTypeName("uint32_t")] uint kind, khaoz_render_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_render_copy_recorded_diagnostics([NativeTypeName("khaoz_renderer_token")] ulong renderer, void* destination, [NativeTypeName("uint32_t")] uint capacity, [NativeTypeName("uint32_t *")] uint* size, [NativeTypeName("uint32_t")] uint kind, khaoz_render_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_render_record([NativeTypeName("khaoz_renderer_token")] ulong renderer, [NativeTypeName("khaoz_gpu_handle")] ulong host_command_list, [NativeTypeName("khaoz_gpu_handle")] ulong host_target, [NativeTypeName("uint32_t")] uint flags, khaoz_render_record_results* results, khaoz_render_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_render_configure_shadow_layout([NativeTypeName("khaoz_renderer_token")] ulong renderer, [NativeTypeName("const khaoz_render_shadow_layout *")] khaoz_render_shadow_layout* layout, khaoz_render_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_render_begin_point_shadows([NativeTypeName("khaoz_renderer_token")] ulong renderer, [NativeTypeName("const khaoz_render_point_shadow_settings *")] khaoz_render_point_shadow_settings* settings, khaoz_render_point_shadow_layout* layout, khaoz_render_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_render_copy_point_shadow_atlas([NativeTypeName("khaoz_renderer_token")] ulong renderer, void* destination, [NativeTypeName("uint32_t")] uint capacity, [NativeTypeName("uint32_t *")] uint* size, [NativeTypeName("uint32_t")] uint transient, khaoz_render_refusal* refusal);

    [NativeTypeName("#define KHAOZ_RENDER_DESCRIPTOR_VERSION 1u")]
    public const uint KHAOZ_RENDER_DESCRIPTOR_VERSION = 1U;

    [NativeTypeName("#define KHAOZ_RENDER_PACKET_VERSION 1u")]
    public const uint KHAOZ_RENDER_PACKET_VERSION = 1U;

    [NativeTypeName("#define KHAOZ_RENDER_PACKET_ALIGNMENT 8u")]
    public const uint KHAOZ_RENDER_PACKET_ALIGNMENT = 8U;

    [NativeTypeName("#define KHAOZ_RENDER_PACKET_NO_BLOCK 0xffffffffu")]
    public const uint KHAOZ_RENDER_PACKET_NO_BLOCK = 0xffffffffU;

    [NativeTypeName("#define KHAOZ_RENDER_NO_PROGRAM_INDEX 0xffffffffu")]
    public const uint KHAOZ_RENDER_NO_PROGRAM_INDEX = 0xffffffffU;

    [NativeTypeName("#define KHAOZ_RENDER_MAX_HOST_COLORS 8u")]
    public const uint KHAOZ_RENDER_MAX_HOST_COLORS = 8U;

    [NativeTypeName("#define KHAOZ_RENDER_NO_DEPTH 0xffffffffu")]
    public const uint KHAOZ_RENDER_NO_DEPTH = 0xffffffffU;

    [NativeTypeName("#define KHAOZ_RENDER_MAX_CASCADES 4u")]
    public const uint KHAOZ_RENDER_MAX_CASCADES = 4U;

    [NativeTypeName("#define KHAOZ_RENDER_POINT_CLUSTER_INTERIOR_SPLITS 23u")]
    public const uint KHAOZ_RENDER_POINT_CLUSTER_INTERIOR_SPLITS = 23U;

    [NativeTypeName("#define KHAOZ_RENDER_MAX_SKIN_BONES 128u")]
    public const uint KHAOZ_RENDER_MAX_SKIN_BONES = 128U;

    [NativeTypeName("#define KHAOZ_RENDER_MAX_PALETTE_ENTRIES 64u")]
    public const uint KHAOZ_RENDER_MAX_PALETTE_ENTRIES = 64U;

    [NativeTypeName("#define KHAOZ_RENDER_BLOOM_WEIGHT_COUNT 9u")]
    public const uint KHAOZ_RENDER_BLOOM_WEIGHT_COUNT = 9U;

    [NativeTypeName("#define KHAOZ_RENDER_MAX_SKY_DISCS 8u")]
    public const uint KHAOZ_RENDER_MAX_SKY_DISCS = 8U;

    [NativeTypeName("#define KHAOZ_RENDER_MAX_FOG_SHADOW_SAMPLES 16u")]
    public const uint KHAOZ_RENDER_MAX_FOG_SHADOW_SAMPLES = 16U;

    [NativeTypeName("#define KHAOZ_RENDER_IRRADIANCE_COEFFICIENTS 9u")]
    public const uint KHAOZ_RENDER_IRRADIANCE_COEFFICIENTS = 9U;

    [NativeTypeName("#define KHAOZ_RENDER_WATER_NO_FOCUS 0xffffffffu")]
    public const uint KHAOZ_RENDER_WATER_NO_FOCUS = 0xffffffffU;

    [NativeTypeName("#define KHAOZ_RENDER_WATER_NO_OPTICS 0xffffffffu")]
    public const uint KHAOZ_RENDER_WATER_NO_OPTICS = 0xffffffffU;

    [NativeTypeName("#define KHAOZ_RENDER_WATER_GRID_RESOLUTION 97u")]
    public const uint KHAOZ_RENDER_WATER_GRID_RESOLUTION = 97U;

    [NativeTypeName("#define KHAOZ_RENDER_WATER_PLANE_SLOT_BYTES 1280u")]
    public const uint KHAOZ_RENDER_WATER_PLANE_SLOT_BYTES = 1280U;

    [NativeTypeName("#define KHAOZ_RENDER_WATER_GRID_SLICE_BYTES 112908u")]
    public const uint KHAOZ_RENDER_WATER_GRID_SLICE_BYTES = 112908U;

    [NativeTypeName("#define KHAOZ_RENDER_WATER_CLIPMAP_MAX_LEVELS 10u")]
    public const uint KHAOZ_RENDER_WATER_CLIPMAP_MAX_LEVELS = 10U;

    [NativeTypeName("#define KHAOZ_RENDER_WATER_CLIPMAP_VERTEX_BYTES 28u")]
    public const uint KHAOZ_RENDER_WATER_CLIPMAP_VERTEX_BYTES = 28U;

    [NativeTypeName("#define KHAOZ_RENDER_WATER_CAUSTIC_SLOT_BYTES 256u")]
    public const uint KHAOZ_RENDER_WATER_CAUSTIC_SLOT_BYTES = 256U;
}
