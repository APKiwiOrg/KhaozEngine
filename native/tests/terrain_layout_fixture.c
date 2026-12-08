#include "khaoz/khaoz_terrain.h"

#include <stddef.h>

_Static_assert(sizeof(khaoz_terrain_vec3) == 12, "normal vector size");
_Static_assert(sizeof(khaoz_terrain_biome_band) == 20, "biome band size");
_Static_assert(offsetof(khaoz_terrain_biome_band, biome) == 16, "band biome offset");
_Static_assert(sizeof(khaoz_terrain_biome_weights) == 28, "biome weights size");
_Static_assert(offsetof(khaoz_terrain_biome_weights, dominant) == 24, "dominant biome offset");
_Static_assert(sizeof(khaoz_terrain_field_sample) == 52, "field sample size");
_Static_assert(offsetof(khaoz_terrain_field_sample, normal) == 8, "field normal offset");
_Static_assert(offsetof(khaoz_terrain_field_sample, weights) == 20, "field weights offset");
_Static_assert(offsetof(khaoz_terrain_field_sample, base_height) == 48, "field base height offset");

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
_Static_assert(offsetof(khaoz_terrain_config_desc, requires_managed_sampling) == 36,
               "managed sampling requirement offset");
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

_Static_assert(sizeof(khaoz_terrain_placement) == 28, "placement size");
_Static_assert(offsetof(khaoz_terrain_placement, variant) == 24, "placement variant offset");
_Static_assert(sizeof(khaoz_terrain_prop_kind) == 8, "prop kind size");
_Static_assert(sizeof(khaoz_terrain_biome_rule) == 16, "biome rule size");
_Static_assert(offsetof(khaoz_terrain_biome_rule, density) == 4, "biome density offset");
_Static_assert(offsetof(khaoz_terrain_biome_rule, kind_offset) == 8, "biome kind offset");
_Static_assert(sizeof(khaoz_terrain_scatter_override) == 16, "scatter override size");
_Static_assert(sizeof(khaoz_terrain_point) == 8, "polygon point size");
_Static_assert(sizeof(khaoz_terrain_area) == 20, "tagged area size");
_Static_assert(offsetof(khaoz_terrain_area, data) == 4, "area payload offset");
_Static_assert(sizeof(khaoz_terrain_scatter_desc) == 160, "scatter descriptor size");
_Static_assert(offsetof(khaoz_terrain_scatter_desc, has_max_height) == 60, "scatter height cap flag offset");
_Static_assert(offsetof(khaoz_terrain_scatter_desc, biomes) == 64, "scatter biome pointer offset");
_Static_assert(offsetof(khaoz_terrain_scatter_desc, kinds) == 80, "scatter kind pointer offset");
_Static_assert(offsetof(khaoz_terrain_scatter_desc, areas) == 96, "scatter area pointer offset");
_Static_assert(offsetof(khaoz_terrain_scatter_desc, points) == 112, "scatter point pointer offset");
_Static_assert(offsetof(khaoz_terrain_scatter_desc, exclusions) == 128, "scatter exclusion pointer offset");
_Static_assert(offsetof(khaoz_terrain_scatter_desc, overrides) == 144, "scatter override pointer offset");
_Static_assert(sizeof(khaoz_terrain_companion_desc) == 96, "companion descriptor size");
_Static_assert(offsetof(khaoz_terrain_companion_desc, has_max_height) == 40, "companion height cap flag offset");
_Static_assert(offsetof(khaoz_terrain_companion_desc, hosts) == 48, "companion host pointer offset");
_Static_assert(offsetof(khaoz_terrain_companion_desc, host_ids) == 64, "companion host ID pointer offset");
_Static_assert(offsetof(khaoz_terrain_companion_desc, kinds) == 80, "companion kind pointer offset");

_Static_assert(sizeof(khaoz_terrain_candidate) == 28, "cover candidate size");
_Static_assert(offsetof(khaoz_terrain_candidate, world_x) == 12, "cover candidate world offset");
_Static_assert(sizeof(khaoz_terrain_cover_desc) == 40, "cover descriptor size");
_Static_assert(offsetof(khaoz_terrain_cover_desc, model_weights) == 24, "cover model weight pointer offset");
_Static_assert(sizeof(khaoz_terrain_cover_surface) == 24, "cover surface size");
_Static_assert(offsetof(khaoz_terrain_cover_surface, normal) == 12, "cover surface normal offset");
_Static_assert(sizeof(khaoz_terrain_cover_decision) == 44, "cover decision size");
_Static_assert(offsetof(khaoz_terrain_cover_decision, evaluated_channels) == 1, "cover channel mask offset");
_Static_assert(offsetof(khaoz_terrain_cover_decision, model_index) == 4, "cover model offset");
_Static_assert(offsetof(khaoz_terrain_cover_decision, position) == 20, "cover position offset");
_Static_assert(offsetof(khaoz_terrain_cover_decision, rank) == 40, "cover rank offset");

int main(void) {
    return khaoz_terrain_sample_field(0, 0, 0, 0, NULL) != KHAOZ_ERROR_INVALID_ARGUMENT ||
           khaoz_terrain_sample_field_lease(0, 0, 0, 0, NULL) != KHAOZ_ERROR_INVALID_ARGUMENT ||
           khaoz_terrain_ground_lease(0, 0, 0, 0, 0, NULL) != KHAOZ_ERROR_INVALID_ARGUMENT ||
           khaoz_terrain_raycast_lease(0, NULL, NULL) != KHAOZ_ERROR_INVALID_ARGUMENT;
}
