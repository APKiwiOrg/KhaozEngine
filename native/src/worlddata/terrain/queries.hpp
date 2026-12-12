#pragma once

#include "field.hpp"

namespace khaoz::worlddata::terrain {

using ground_sample = khaoz_terrain_ground_sample;
using ray_desc = khaoz_terrain_ray_desc;
using ray_hit = khaoz_terrain_ray_hit;

inline constexpr uint32_t ground_height_channel = KHAOZ_TERRAIN_GROUND_HEIGHT;
inline constexpr uint32_t ground_normal_channel = KHAOZ_TERRAIN_GROUND_NORMAL;
inline constexpr uint32_t ground_walkable_channel = KHAOZ_TERRAIN_GROUND_WALKABLE;
inline constexpr uint32_t all_ground_channels = ground_height_channel | ground_normal_channel | ground_walkable_channel;

ground_sample sample_ground(const fp::FpScope& scope, const version& snapshot, float x, float z,
                            float max_slope_radians, uint32_t channels);
ray_hit raycast(const fp::FpScope& scope, const version& snapshot, const ray_desc& ray);
float advance_ray_distance(float distance, const ray_desc& ray) noexcept;

} // namespace khaoz::worlddata::terrain
