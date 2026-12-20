#include "biomes.hpp"

#include "noise.hpp"

#include <algorithm>
#include <iterator>
#include <limits>

namespace khaoz::worlddata::terrain {

namespace {

constexpr float infinity = std::numeric_limits<float>::infinity();
constexpr biome_band meadow{-infinity, infinity, 0.0f, 0.0f, 0, {}};

float band_weight(const fp::FpScope& scope, const biome_band& band, float blend, float z) noexcept {
    const float rise = band.start == -infinity ? 1.0f : smooth_step(scope, band.start - blend, band.start + blend, z);
    const float fall = band.end == infinity ? 1.0f : 1.0f - smooth_step(scope, band.end - blend, band.end + blend, z);
    return rise * fall;
}

struct gap_blend {
    std::size_t first;
    float first_weight;
    std::size_t second;
    float second_weight;
    std::size_t dominant;
};

gap_blend single_band(std::size_t band, std::size_t end) noexcept { return {band, 1.0f, end, 0.0f, band}; }

gap_blend blend_gap(const fp::FpScope& scope, biome_profile profile, float z) noexcept {
    const auto end = profile.bands.size();
    auto left = end;
    auto right = end;
    float left_edge = -infinity;
    float right_edge = infinity;
    for (std::size_t i = 0; i < end; ++i) {
        const auto& band = profile.bands[i];
        const float support_end = band.end + profile.blend;
        if (support_end <= z && support_end > left_edge) {
            left = i;
            left_edge = support_end;
        }
        const float support_start = band.start - profile.blend;
        if (support_start >= z && support_start < right_edge) {
            right = i;
            right_edge = support_start;
        }
    }

    if (left == end)
        return single_band(right == end ? 0 : right, end);
    if (right == end)
        return single_band(left, end);
    if (left == right || right_edge <= left_edge)
        return single_band(std::min(left, right), end);

    const float right_weight = smooth_step(scope, left_edge, right_edge, z);
    const float left_weight = 1.0f - right_weight;
    auto dominant = std::min(left, right);
    if (left_weight > right_weight)
        dominant = left;
    if (right_weight > left_weight)
        dominant = right;
    return {left, left_weight, right, right_weight, dominant};
}

struct band_total {
    float sum;
    uint8_t dominant;
};

struct shape_accumulator {
    biome_shape shape;

    void add(const biome_band& band, float weight) noexcept {
        shape.base_height += weight * band.base_height;
        shape.hill_amplitude += weight * band.hill_amplitude;
    }

    biome_shape normalized(band_total total) const noexcept {
        return {shape.base_height / total.sum, shape.hill_amplitude / total.sum};
    }

    biome_shape gap(biome_profile profile, const gap_blend& weights) noexcept {
        const auto& first = profile.bands[weights.first];
        shape = {weights.first_weight * first.base_height, weights.first_weight * first.hill_amplitude};
        if (weights.second < profile.bands.size())
            add(profile.bands[weights.second], weights.second_weight);
        return shape;
    }
};

struct weight_accumulator {
    biome_weights weights{};

    void add(const biome_band& band, float weight) noexcept {
        if (band.biome < std::size(weights.shares))
            weights.shares[band.biome] += weight;
    }

    biome_weights normalized(band_total total) noexcept {
        for (float& share : weights.shares)
            share /= total.sum;
        weights.dominant = total.dominant;
        return weights;
    }

    biome_weights gap(biome_profile profile, const gap_blend& blend) noexcept {
        weights = {};
        add(profile.bands[blend.first], blend.first_weight);
        if (blend.second < profile.bands.size())
            add(profile.bands[blend.second], blend.second_weight);
        weights.dominant = profile.bands[blend.dominant].biome;
        return weights;
    }
};

template <class Accumulator> auto evaluate(const fp::FpScope& scope, biome_profile profile, float z) noexcept {
    if (profile.bands.empty())
        profile.bands = std::span{&meadow, 1};
    profile.blend = max_dotnet(0.001f, profile.blend);
    Accumulator result{};
    float sum = 0.0f;
    float best_weight = -1.0f;
    uint8_t dominant = profile.bands.front().biome;
    for (const auto& band : profile.bands) {
        const float weight = band_weight(scope, band, profile.blend, z);
        sum += weight;
        result.add(band, weight);
        if (weight > best_weight) {
            best_weight = weight;
            dominant = band.biome;
        }
    }
    if (sum == 0.0f)
        return result.gap(profile, blend_gap(scope, profile, z));
    return result.normalized({sum, dominant});
}

} // namespace

biome_shape shape_at(const fp::FpScope& scope, biome_profile profile, float z) noexcept {
    return evaluate<shape_accumulator>(scope, profile, z);
}

biome_weights weights_at(const fp::FpScope& scope, biome_profile profile, float z) noexcept {
    return evaluate<weight_accumulator>(scope, profile, z);
}

} // namespace khaoz::worlddata::terrain
