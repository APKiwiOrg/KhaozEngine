#include "khaoz/khaoz_terrain.h"

#include <stddef.h>

_Static_assert(sizeof(khaoz_terrain_vec3) == 12, "normal vector size");
_Static_assert(sizeof(khaoz_terrain_biome_band) == 20, "biome band size");
_Static_assert(offsetof(khaoz_terrain_biome_band, biome) == 16, "band biome offset");
_Static_assert(sizeof(khaoz_terrain_biome_weights) == 28, "biome weights size");
_Static_assert(offsetof(khaoz_terrain_biome_weights, dominant) == 24, "dominant biome offset");
_Static_assert(sizeof(khaoz_terrain_field_sample) == 48, "field sample size");
_Static_assert(offsetof(khaoz_terrain_field_sample, normal) == 8, "field normal offset");
_Static_assert(offsetof(khaoz_terrain_field_sample, weights) == 20, "field weights offset");

_Static_assert(sizeof(khaoz_terrain_ground_sample) == 20, "ground sample size");
_Static_assert(offsetof(khaoz_terrain_ground_sample, normal) == 4, "ground normal offset");
_Static_assert(offsetof(khaoz_terrain_ground_sample, walkable) == 16, "walkable offset");
_Static_assert(sizeof(khaoz_terrain_ray_desc) == 44, "ray descriptor size");
_Static_assert(offsetof(khaoz_terrain_ray_desc, origin) == 8, "ray origin offset");
_Static_assert(offsetof(khaoz_terrain_ray_desc, direction) == 20, "ray direction offset");
_Static_assert(offsetof(khaoz_terrain_ray_desc, max_distance) == 32, "ray maximum distance offset");
_Static_assert(offsetof(khaoz_terrain_ray_desc, step) == 36, "ray step offset");
_Static_assert(offsetof(khaoz_terrain_ray_desc, bisect_iterations) == 40, "ray bisections offset");
_Static_assert(sizeof(khaoz_terrain_ray_hit) == 16, "ray hit size");
_Static_assert(offsetof(khaoz_terrain_ray_hit, hit) == 12, "ray hit flag offset");

_Static_assert(sizeof(khaoz_terrain_lake) == 24, "lake constructor size");
_Static_assert(sizeof(khaoz_terrain_ridge) == 32, "ridge constructor size");
_Static_assert(sizeof(khaoz_terrain_flatten) == 20, "flatten constructor size");
_Static_assert(sizeof(khaoz_terrain_rim) == 40, "rim constructor size");
_Static_assert(offsetof(khaoz_terrain_rim, seed) == 28, "rim seed offset");
_Static_assert(offsetof(khaoz_terrain_rim, pass_offset) == 32, "rim pass offset");
_Static_assert(offsetof(khaoz_terrain_rim, pass_count) == 36, "rim pass count offset");
_Static_assert(sizeof(khaoz_terrain_feature) == 44, "tagged feature size");
_Static_assert(offsetof(khaoz_terrain_feature, data) == 4, "feature payload offset");
_Static_assert(sizeof(khaoz_terrain_rim_pass) == 12, "rim pass size");

_Static_assert(sizeof(khaoz_terrain_config_desc) == 88, "config descriptor size");
_Static_assert(offsetof(khaoz_terrain_config_desc, bands) == 40, "band pointer offset");
_Static_assert(offsetof(khaoz_terrain_config_desc, band_count) == 48, "band count offset");
_Static_assert(offsetof(khaoz_terrain_config_desc, features) == 56, "feature pointer offset");
_Static_assert(offsetof(khaoz_terrain_config_desc, feature_count) == 64, "feature count offset");
_Static_assert(offsetof(khaoz_terrain_config_desc, passes) == 72, "pass pointer offset");
_Static_assert(offsetof(khaoz_terrain_config_desc, pass_count) == 80, "pass count offset");

_Static_assert(sizeof(khaoz_terrain_tile_coord) == 8, "tile coordinate size");
_Static_assert(sizeof(khaoz_terrain_sculpt_tile) == 4104, "sculpt upsert size");
_Static_assert(offsetof(khaoz_terrain_sculpt_tile, deltas) == 8, "sculpt deltas offset");
_Static_assert(sizeof(khaoz_terrain_sculpt_patch_desc) == 48, "sculpt descriptor size");
_Static_assert(offsetof(khaoz_terrain_sculpt_patch_desc, removals) == 16, "sculpt removal pointer offset");
_Static_assert(offsetof(khaoz_terrain_sculpt_patch_desc, removal_count) == 24, "sculpt removal count offset");
_Static_assert(offsetof(khaoz_terrain_sculpt_patch_desc, upserts) == 32, "sculpt upsert pointer offset");
_Static_assert(offsetof(khaoz_terrain_sculpt_patch_desc, upsert_count) == 40, "sculpt upsert count offset");

int main(void) { return khaoz_terrain_sample_field(0, 0, 0, 0, NULL) != KHAOZ_ERROR_INVALID_ARGUMENT; }
