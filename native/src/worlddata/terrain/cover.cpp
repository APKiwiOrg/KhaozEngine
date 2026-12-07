#include "cover.hpp"

#include <array>
#include <cmath>
#include <numbers>
#include <span>
#include <vector>

namespace khaoz::worlddata::terrain {
namespace {

constexpr uint32_t jitter_x_channel = 0;
constexpr uint32_t jitter_z_channel = 1;
constexpr uint32_t density_channel = 2;
constexpr uint32_t model_channel = 3;
constexpr uint32_t scale_channel = 4;
constexpr uint32_t yaw_channel = 5;
constexpr uint32_t rank_channel = 6;
constexpr std::array<uint64_t, cover_channel_count> salts{
    0x60b7a3d53b14c2a1ULL, 0x91e10da5c79e7b1dULL, 0xd18a40b4f35062c7ULL, 0xa4fbcb9528163e09ULL,
    0x9c3c8d7e5f2a61b4ULL, 0x3d17f0a58c6b42e9ULL, 0xe2a86149b7d30c5fULL};
constexpr float tau = 2.0f * std::numbers::pi_v<float>;

bool valid_sample(const cover_surface& surface) noexcept {
    const auto& normal = surface.normal;
    return std::isfinite(surface.height) && std::isfinite(surface.density) && surface.density >= 0.0f &&
           surface.density <= 1.0f && std::isfinite(normal.x) && std::isfinite(normal.y) && std::isfinite(normal.z) &&
           normal.y > 0.0f && length_squared_dotnet(normal) >= 1e-12f;
}

uint32_t pick_model(std::span<const float> weights, float target) noexcept {
    float running = 0.0f;
    for (uint32_t i = 0; i < weights.size(); ++i) {
        running += weights[i];
        if (target < running)
            return i;
    }
    return static_cast<uint32_t>(weights.size() - 1);
}

} // namespace

float cover_channel(const fp::FpScope&, cover_address address, uint32_t channel) noexcept {
    const uint64_t key =
        (static_cast<uint64_t>(static_cast<uint32_t>(address.x)) << 32u) | static_cast<uint32_t>(address.z);
    uint64_t value =
        key ^ (static_cast<uint64_t>(static_cast<uint32_t>(address.seed)) * 0x9e3779b97f4a7c15ULL) ^ salts[channel];
    value = (value ^ (value >> 30u)) * 0xbf58476d1ce4e5b9ULL;
    value = (value ^ (value >> 27u)) * 0x94d049bb133111ebULL;
    value ^= value >> 31u;
    return static_cast<float>(value >> 40u) * (1.0f / 16777216.0f);
}

cover_candidate make_cover_candidate(const fp::FpScope& scope, cover_address address, float spacing) noexcept {
    const float jitter_x = cover_channel(scope, address, jitter_x_channel);
    const float jitter_z = cover_channel(scope, address, jitter_z_channel);
    return {address.x,
            address.z,
            address.seed,
            (static_cast<float>(address.x) + jitter_x - 0.5f) * spacing,
            (static_cast<float>(address.z) + jitter_z - 0.5f) * spacing,
            jitter_x,
            jitter_z};
}

khaoz_status decide_cover(const fp::FpScope& scope, const cover_desc& desc, const cover_candidate& candidate,
                          const cover_surface& surface, cover_decision& decision) {
    if (surface.present > 1 || (surface.present && !valid_sample(surface)))
        return KHAOZ_ERROR_INVALID_ARGUMENT;

    cover_decision result{};
    const auto hash = [&](uint32_t channel) {
        result.evaluated_channels |= static_cast<uint8_t>(1u << channel);
        return cover_channel(scope, {candidate.x, candidate.z, candidate.seed}, channel);
    };

    if (!surface.present)
        result.kind = KHAOZ_TERRAIN_COVER_OUTSIDE_SURFACE;
    else if (surface.density == 0.0f)
        result.kind = KHAOZ_TERRAIN_COVER_ZERO_DENSITY;
    else if (hash(density_channel) >= surface.density)
        result.kind = KHAOZ_TERRAIN_COVER_DENSITY_REJECTED;
    else {
        const std::vector<float> weights(desc.model_weights, desc.model_weights + desc.model_count);
        result.kind = KHAOZ_TERRAIN_COVER_ACCEPTED;
        result.model_index = pick_model(weights, hash(model_channel) * desc.total_weight);
        result.scale = desc.scale_min + hash(scale_channel) * (desc.scale_max - desc.scale_min);
        result.yaw = hash(yaw_channel) * tau;
        result.normal = normalize_dotnet(surface.normal);
        result.position = {candidate.world_x + result.normal.x * desc.root_offset,
                           surface.height + result.normal.y * desc.root_offset,
                           candidate.world_z + result.normal.z * desc.root_offset};
        result.rank = hash(rank_channel);
    }

    decision = result;
    return KHAOZ_OK;
}

} // namespace khaoz::worlddata::terrain
