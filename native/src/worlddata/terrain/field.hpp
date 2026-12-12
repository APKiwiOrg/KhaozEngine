#pragma once

#include "biomes.hpp"
#include "noise.hpp"
#include "worlddata/store/version.hpp"

#include <array>
#include <optional>

namespace khaoz::worlddata {
class document;
}

namespace khaoz::worlddata::terrain {

using vec3 = khaoz_terrain_vec3;
using config_desc = khaoz_terrain_config_desc;
using field_sample = khaoz_terrain_field_sample;

inline constexpr block_key config_key{1, 0, 0, 0, 0};

bool valid_config(const config_desc& desc) noexcept;
void draft_config(const fp::FpScope& scope, document& owner, const config_desc& desc);
std::optional<bool> managed_sampling_requirement(const version& snapshot) noexcept;
float sample_water_level(const version& snapshot);
struct field_heights {
    float base;
    float composed;
};

field_heights sample_heights(const fp::FpScope& scope, const version& snapshot, point position, bool compose);
float sample_height(const fp::FpScope& scope, const version& snapshot, float x, float z);
vec3 sample_normal(const fp::FpScope& scope, const version& snapshot, float x, float z);
biome_weights sample_biomes(const fp::FpScope& scope, const version& snapshot, float z);
std::array<point, 4> normal_taps(point position, float step) noexcept;
float length_squared_dotnet(vec3 value) noexcept;
vec3 normalize_dotnet(vec3 value) noexcept;

} // namespace khaoz::worlddata::terrain
