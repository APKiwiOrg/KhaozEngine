#ifndef KHAOZ_TERRAIN_H
#define KHAOZ_TERRAIN_H

#include "khaoz_worldstore.h"

#ifdef __cplusplus
extern "C" {
#endif

typedef struct khaoz_terrain_vec3 {
    float x;
    float y;
    float z;
} khaoz_terrain_vec3;

typedef struct khaoz_terrain_biome_band {
    float start;
    float end;
    float base_height;
    float hill_amplitude;
    uint8_t biome;
    uint8_t reserved[3];
} khaoz_terrain_biome_band;

typedef struct khaoz_terrain_biome_weights {
    float shares[6];
    uint8_t dominant;
    uint8_t reserved[3];
} khaoz_terrain_biome_weights;

enum khaoz_terrain_field_channels {
    KHAOZ_TERRAIN_HEIGHT = 1,
    KHAOZ_TERRAIN_NORMAL = 2,
    KHAOZ_TERRAIN_DOMINANT = 4,
    KHAOZ_TERRAIN_WEIGHTS = 8,
    KHAOZ_TERRAIN_WATER_LEVEL = 16,
    KHAOZ_TERRAIN_BASE_HEIGHT = 32
};

typedef struct khaoz_terrain_field_sample {
    float height;
    float water_level;
    khaoz_terrain_vec3 normal;
    khaoz_terrain_biome_weights weights;
    float base_height;
} khaoz_terrain_field_sample;

enum khaoz_terrain_ground_channels {
    KHAOZ_TERRAIN_GROUND_HEIGHT = 1,
    KHAOZ_TERRAIN_GROUND_NORMAL = 2,
    KHAOZ_TERRAIN_GROUND_WALKABLE = 4
};

typedef struct khaoz_terrain_ground_sample {
    float height;
    khaoz_terrain_vec3 normal;
    uint8_t walkable;
    uint8_t reserved[3];
} khaoz_terrain_ground_sample;

typedef struct khaoz_terrain_ray_desc {
    uint32_t byte_size;
    uint32_t abi_version;
    khaoz_terrain_vec3 origin;
    khaoz_terrain_vec3 direction;
    float max_distance;
    float step;
    int32_t bisect_iterations;
} khaoz_terrain_ray_desc;

typedef struct khaoz_terrain_ray_hit {
    khaoz_terrain_vec3 position;
    uint8_t hit;
    uint8_t reserved[3];
} khaoz_terrain_ray_hit;

enum khaoz_terrain_feature_kind {
    KHAOZ_TERRAIN_LAKE = 0,
    KHAOZ_TERRAIN_RIDGE = 1,
    KHAOZ_TERRAIN_FLATTEN = 2,
    KHAOZ_TERRAIN_RIM = 3
};

typedef struct khaoz_terrain_lake {
    float center_x;
    float center_z;
    float radius;
    float depth;
    float inner_fraction;
    float outer_fraction;
} khaoz_terrain_lake;

typedef struct khaoz_terrain_ridge {
    float point_x;
    float point_z;
    float direction_x;
    float direction_z;
    float height;
    float width;
    float pass_along;
    float pass_width;
} khaoz_terrain_ridge;

typedef struct khaoz_terrain_flatten {
    float center_x;
    float center_z;
    float radius;
    float target_height;
    float blend;
} khaoz_terrain_flatten;

typedef struct khaoz_terrain_rim {
    float center_x;
    float center_z;
    float inner_radius;
    float outer_radius;
    float wall_height;
    float ruggedness;
    float crest_frequency;
    int32_t seed;
    uint32_t pass_offset;
    uint32_t pass_count;
} khaoz_terrain_rim;

typedef union khaoz_terrain_feature_data {
    khaoz_terrain_lake lake;
    khaoz_terrain_ridge ridge;
    khaoz_terrain_flatten flatten;
    khaoz_terrain_rim rim;
} khaoz_terrain_feature_data;

typedef struct khaoz_terrain_feature {
    uint32_t kind;
    khaoz_terrain_feature_data data;
} khaoz_terrain_feature;

/* Pass widths are stored RimPass values, including zeros from a default pass. */
typedef struct khaoz_terrain_rim_pass {
    float angle_radians;
    float half_width;
    float falloff;
} khaoz_terrain_rim_pass;

typedef struct khaoz_terrain_config_desc {
    uint32_t byte_size;
    uint32_t abi_version;
    int32_t seed;
    int32_t detail_octaves;
    float water_level;
    float biome_blend;
    float gentle_frequency;
    float gentle_amplitude;
    float detail_frequency;
    /* Nonzero when the snapshot needs managed sampling to produce complete chunks. */
    uint32_t requires_managed_sampling;
    const khaoz_terrain_biome_band* bands;
    uint32_t band_count;
    uint32_t reserved1;
    const khaoz_terrain_feature* features;
    uint32_t feature_count;
    uint32_t reserved2;
    const khaoz_terrain_rim_pass* passes;
    uint32_t pass_count;
    uint32_t reserved3;
} khaoz_terrain_config_desc;

typedef struct khaoz_terrain_tile_coord {
    int32_t tile_x;
    int32_t tile_z;
} khaoz_terrain_tile_coord;

typedef struct khaoz_terrain_sculpt_tile {
    int32_t tile_x;
    int32_t tile_z;
    float deltas[1024];
} khaoz_terrain_sculpt_tile;

typedef struct khaoz_terrain_sculpt_patch_desc {
    uint32_t byte_size;
    uint32_t abi_version;
    float cell_size;
    uint32_t reserved0;
    const khaoz_terrain_tile_coord* removals;
    uint32_t removal_count;
    uint32_t reserved1;
    const khaoz_terrain_sculpt_tile* upserts;
    uint32_t upsert_count;
    uint32_t reserved2;
} khaoz_terrain_sculpt_patch_desc;

typedef struct khaoz_terrain_placement {
    uint32_t id_index;
    float x;
    float y;
    float z;
    float scale;
    float yaw;
    int32_t variant;
} khaoz_terrain_placement;

typedef struct khaoz_terrain_prop_kind {
    uint32_t id_index;
    float weight;
} khaoz_terrain_prop_kind;

typedef struct khaoz_terrain_biome_rule {
    uint8_t biome;
    uint8_t reserved[3];
    float density;
    uint32_t kind_offset;
    uint32_t kind_count;
} khaoz_terrain_biome_rule;

typedef struct khaoz_terrain_scatter_override {
    uint32_t area_index;
    float density_multiplier;
    uint32_t kind_offset;
    uint32_t kind_count;
} khaoz_terrain_scatter_override;

enum khaoz_terrain_area_kind {
    KHAOZ_TERRAIN_AREA_DISC = 0,
    KHAOZ_TERRAIN_AREA_BOX = 1,
    KHAOZ_TERRAIN_AREA_POLYGON = 2
};

typedef struct khaoz_terrain_point {
    float x;
    float z;
} khaoz_terrain_point;

typedef struct khaoz_terrain_disc {
    float center_x;
    float center_z;
    float radius;
    uint32_t reserved;
} khaoz_terrain_disc;

typedef struct khaoz_terrain_box {
    float min_x;
    float min_z;
    float max_x;
    float max_z;
} khaoz_terrain_box;

typedef struct khaoz_terrain_polygon {
    uint32_t point_offset;
    uint32_t point_count;
    uint32_t reserved[2];
} khaoz_terrain_polygon;

typedef union khaoz_terrain_area_data {
    khaoz_terrain_disc disc;
    khaoz_terrain_box box;
    khaoz_terrain_polygon polygon;
} khaoz_terrain_area_data;

typedef struct khaoz_terrain_area {
    uint32_t kind;
    khaoz_terrain_area_data data;
} khaoz_terrain_area;

typedef struct khaoz_terrain_scatter_desc {
    uint32_t byte_size;
    uint32_t abi_version;
    int32_t seed;
    float cell_size;
    float jitter;
    float clearing_radius;
    float clearing_center_x;
    float clearing_center_z;
    float scale_min;
    float scale_max;
    float max_height;
    float min_x;
    float min_z;
    float max_x;
    float max_z;
    uint8_t has_max_height;
    uint8_t reserved0[3];
    const khaoz_terrain_biome_rule* biomes;
    uint32_t biome_count;
    uint32_t reserved1;
    const khaoz_terrain_prop_kind* kinds;
    uint32_t kind_count;
    uint32_t reserved2;
    const khaoz_terrain_area* areas;
    uint32_t area_count;
    uint32_t reserved3;
    const khaoz_terrain_point* points;
    uint32_t point_count;
    uint32_t reserved4;
    const uint32_t* exclusions;
    uint32_t exclusion_count;
    uint32_t reserved5;
    const khaoz_terrain_scatter_override* overrides;
    uint32_t override_count;
    uint32_t reserved6;
} khaoz_terrain_scatter_desc;

typedef struct khaoz_terrain_companion_desc {
    uint32_t byte_size;
    uint32_t abi_version;
    int32_t seed;
    int32_t count_min;
    int32_t count_max;
    float radius_min;
    float radius_max;
    float scale_min;
    float scale_max;
    float max_height;
    uint8_t has_max_height;
    uint8_t reserved0[7];
    const khaoz_terrain_placement* hosts;
    uint32_t host_count;
    uint32_t reserved1;
    const uint32_t* host_ids;
    uint32_t host_id_count;
    uint32_t reserved2;
    const khaoz_terrain_prop_kind* kinds;
    uint32_t kind_count;
    uint32_t reserved3;
} khaoz_terrain_companion_desc;

typedef struct khaoz_terrain_candidate {
    int32_t x;
    int32_t z;
    int32_t seed;
    float world_x;
    float world_z;
    float jitter_x;
    float jitter_z;
} khaoz_terrain_candidate;

typedef struct khaoz_terrain_cover_desc {
    uint32_t byte_size;
    uint32_t abi_version;
    float scale_min;
    float scale_max;
    float root_offset;
    float total_weight;
    const float* model_weights;
    uint32_t model_count;
    uint32_t reserved;
} khaoz_terrain_cover_desc;

typedef struct khaoz_terrain_cover_surface {
    uint8_t present;
    uint8_t reserved[3];
    float height;
    float density;
    khaoz_terrain_vec3 normal;
} khaoz_terrain_cover_surface;

enum khaoz_terrain_cover_decision_kind {
    KHAOZ_TERRAIN_COVER_OUTSIDE_AREA = 0,
    KHAOZ_TERRAIN_COVER_OUTSIDE_SURFACE = 1,
    KHAOZ_TERRAIN_COVER_ZERO_DENSITY = 2,
    KHAOZ_TERRAIN_COVER_DENSITY_REJECTED = 3,
    KHAOZ_TERRAIN_COVER_ACCEPTED = 4
};

typedef struct khaoz_terrain_cover_decision {
    uint8_t kind;
    uint8_t evaluated_channels; /* Bit i records a channel read by cover_decide. */
    uint8_t reserved[2];
    uint32_t model_index;
    khaoz_terrain_vec3 normal;
    khaoz_terrain_vec3 position;
    float scale;
    float yaw;
    float rank;
} khaoz_terrain_cover_decision;

/* Use one live lease and the same settings for sizing and fill. Short reads leave dst untouched. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_terrain_scatter(khaoz_worldstore_token lease,
                                                        const khaoz_terrain_scatter_desc* desc,
                                                        khaoz_terrain_placement* dst, uint32_t cap,
                                                        khaoz_worldstore_change_counts* counts);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_terrain_scatter_companions(khaoz_worldstore_token lease,
                                                                   const khaoz_terrain_companion_desc* desc,
                                                                   khaoz_terrain_placement* dst, uint32_t cap,
                                                                   khaoz_worldstore_change_counts* counts);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_terrain_cover_candidate(int32_t x, int32_t z, int32_t seed, float spacing,
                                                                khaoz_terrain_candidate* candidate);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_terrain_cover_channel(int32_t x, int32_t z, int32_t seed, int32_t channel,
                                                              float* value);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_terrain_cover_decide(const khaoz_terrain_cover_desc* desc,
                                                             const khaoz_terrain_candidate* candidate,
                                                             const khaoz_terrain_cover_surface* surface,
                                                             khaoz_terrain_cover_decision* decision);

/* The document has one writer. Config and patch inputs are copied during the call. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_terrain_set_config(khaoz_worldstore_token token,
                                                           const khaoz_terrain_config_desc* desc);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_terrain_patch_sculpt(khaoz_worldstore_token token,
                                                             const khaoz_terrain_sculpt_patch_desc* desc);
/* Samples one current version. Base height precedes features and sculpt. Unrequested fields are zero. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_terrain_sample_field(khaoz_worldstore_token token, float x, float z,
                                                             uint32_t channels, khaoz_terrain_field_sample* sample);
/* Samples one current version. Unrequested fields are zero and the slope cutoff is inclusive. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_terrain_ground(khaoz_worldstore_token token, float x, float z,
                                                       float max_slope_radians, uint32_t channels,
                                                       khaoz_terrain_ground_sample* sample);
/* Marches origin + direction * t through max_distance on one version. A miss writes a zero record. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_terrain_raycast(khaoz_worldstore_token token,
                                                        const khaoz_terrain_ray_desc* desc, khaoz_terrain_ray_hit* hit);
/* These queries sample the retained version even after its document publishes or is destroyed. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_terrain_sample_field_lease(khaoz_worldstore_token lease, float x, float z,
                                                                   uint32_t channels,
                                                                   khaoz_terrain_field_sample* sample);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_terrain_ground_lease(khaoz_worldstore_token lease, float x, float z,
                                                             float max_slope_radians, uint32_t channels,
                                                             khaoz_terrain_ground_sample* sample);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_terrain_raycast_lease(khaoz_worldstore_token lease,
                                                              const khaoz_terrain_ray_desc* desc,
                                                              khaoz_terrain_ray_hit* hit);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_terrain_apply_feature(const khaoz_terrain_feature* feature,
                                                              const khaoz_terrain_rim_pass* passes, uint32_t pass_count,
                                                              float x, float z, float height, float* result);
KHAOZ_API float KHAOZ_CALL khaoz_terrain_sculpt_delta(float fx, float fz, float d00, float d10, float d01, float d11);

KHAOZ_API float KHAOZ_CALL khaoz_terrain_smooth_step(float a, float b, float x);
KHAOZ_API float KHAOZ_CALL khaoz_terrain_hash2(int32_t gx, int32_t gz, int32_t seed);
KHAOZ_API float KHAOZ_CALL khaoz_terrain_value_noise(float x, float z, int32_t seed);
KHAOZ_API float KHAOZ_CALL khaoz_terrain_fbm(float x, float z, int32_t seed, int32_t octaves, float lacunarity,
                                             float gain);
KHAOZ_API float KHAOZ_CALL khaoz_terrain_turbulence(float x, float z, int32_t seed, int32_t octaves, float lacunarity,
                                                    float gain);

#ifdef __cplusplus
}
#endif

#endif
