#include "field.hpp"

#include "features.hpp"
#include "sculpt.hpp"
#include "worlddata/store/document.hpp"

#include <algorithm>
#include <cmath>
#include <utility>
#include <vector>

namespace khaoz::worlddata::terrain {

namespace {

struct terrain_config final : block {
    int32_t seed = 1;
    int32_t detail_octaves = 4;
    float water_level = 0.0f;
    float biome_blend = 24.0f;
    float gentle_frequency = 0.02f;
    float gentle_amplitude = 1.5f;
    float detail_frequency = 0.03f;
    bool requires_managed_sampling = false;
    std::vector<biome_band> bands;
    std::vector<feature> features;
    std::vector<rim_pass> passes;

    biome_profile biomes() const noexcept { return {bands, biome_blend}; }
};

const terrain_config& config_at(const version& snapshot) {
    static const terrain_config defaults;
    const auto* value = static_cast<const terrain_config*>(snapshot.find(config_key));
    return value ? *value : defaults;
}

float base_height_at(const fp::FpScope& scope, const terrain_config& config, point position) {
    const auto shape = shape_at(scope, config.biomes(), position.z);
    const float gentle =
        config.gentle_amplitude *
        octave_noise(scope, {position.x * config.gentle_frequency, position.z * config.gentle_frequency}, config.seed,
                     {}, noise_kind::signed_value);
    const float detail =
        octave_noise(scope, {position.x * config.detail_frequency, position.z * config.detail_frequency}, config.seed,
                     {config.detail_octaves}, noise_kind::turbulence);
    return shape.base_height + gentle + shape.hill_amplitude * detail;
}

float compose_height(const fp::FpScope& scope, const version& snapshot, const terrain_config& config, point position,
                     float cell_size, float height) {

    for (const auto& value : config.features)
        height = apply_feature(scope, value, config.passes, position, height);

    if (cell_size > 0.0f)
        height += sample_sculpt(scope, snapshot, position, cell_size);
    return height;
}

float height_at(const fp::FpScope& scope, const version& snapshot, const terrain_config& config, point position,
                float cell_size) {
    return compose_height(scope, snapshot, config, position, cell_size, base_height_at(scope, config, position));
}

} // namespace

bool valid_config(const config_desc& desc) noexcept {
    if ((desc.band_count && !desc.bands) || (desc.feature_count && !desc.features) || (desc.pass_count && !desc.passes))
        return false;
    return std::ranges::all_of(std::span{desc.features, desc.feature_count},
                               [&](const feature& value) { return valid_feature(value, desc.pass_count); });
}

void draft_config(const fp::FpScope& scope, document& owner, const config_desc& desc) {
    terrain_config config;
    config.seed = desc.seed;
    config.detail_octaves = desc.detail_octaves;
    config.water_level = desc.water_level;
    config.biome_blend = desc.biome_blend;
    config.gentle_frequency = desc.gentle_frequency;
    config.gentle_amplitude = desc.gentle_amplitude;
    config.detail_frequency = desc.detail_frequency;
    config.requires_managed_sampling = desc.requires_managed_sampling != 0;
    const auto bands = std::span{desc.bands, desc.band_count};
    const auto passes = std::span{desc.passes, desc.pass_count};
    config.bands.assign(bands.begin(), bands.end());
    config.passes.assign(passes.begin(), passes.end());
    config.features.reserve(desc.feature_count);
    for (const auto& value : std::span{desc.features, desc.feature_count})
        config.features.push_back(prepare_feature(scope, value));

    owner.draft<terrain_config>(config_key, change_cause::edit) = std::move(config);
}

std::optional<bool> managed_sampling_requirement(const version& snapshot) noexcept {
    const auto* value = static_cast<const terrain_config*>(snapshot.find(config_key));
    if (!value)
        return std::nullopt;
    return value->requires_managed_sampling;
}

float sample_water_level(const version& snapshot) { return config_at(snapshot).water_level; }

field_heights sample_heights(const fp::FpScope& scope, const version& snapshot, point position, bool compose) {
    const auto& config = config_at(snapshot);
    const float base = base_height_at(scope, config, position);
    const float composed =
        compose ? compose_height(scope, snapshot, config, position, sculpt_cell_size(snapshot), base) : 0.0f;
    return {base, composed};
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): Terrain samplers use the world X, Z order.
float sample_height(const fp::FpScope& scope, const version& snapshot, float x, float z) {
    return height_at(scope, snapshot, config_at(snapshot), {x, z}, sculpt_cell_size(snapshot));
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): Terrain samplers use the world X, Z order.
vec3 sample_normal(const fp::FpScope& scope, const version& snapshot, float x, float z) {
    const auto& config = config_at(snapshot);
    const float cell_size = sculpt_cell_size(snapshot);
    const float step = cell_size > 0.0f ? cell_size : 1.0f;
    const auto [xp, xm, zp, zm] = normal_taps({x, z}, step);
    const float hxp = height_at(scope, snapshot, config, xp, cell_size);
    const float hxm = height_at(scope, snapshot, config, xm, cell_size);
    const float hzp = height_at(scope, snapshot, config, zp, cell_size);
    const float hzm = height_at(scope, snapshot, config, zm, cell_size);
    return normalize_dotnet({-(hxp - hxm) / (2.0f * step), 1.0f, -(hzp - hzm) / (2.0f * step)});
}

biome_weights sample_biomes(const fp::FpScope& scope, const version& snapshot, float z) {
    return weights_at(scope, config_at(snapshot).biomes(), z);
}

std::array<point, 4> normal_taps(point position, float step) noexcept {
    const auto [x, z] = position;
    return {{{x + step, z}, {x - step, z}, {x, z + step}, {x, z - step}}};
}

float length_squared_dotnet(vec3 value) noexcept {
    // .NET Vector3.Dot uses Vector128's pairwise reduction with a zero fourth lane.
    const float xy = value.x * value.x + value.y * value.y;
    const float zw = value.z * value.z + 0.0f;
    return xy + zw;
}

vec3 normalize_dotnet(vec3 value) noexcept {
    const float length = std::sqrt(length_squared_dotnet(value));
    return {value.x / length, value.y / length, value.z / length};
}

} // namespace khaoz::worlddata::terrain
