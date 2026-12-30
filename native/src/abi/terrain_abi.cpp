#include "abi_guard.hpp"
#include "abi_version.hpp"
#include "common/fp_scope.hpp"
#include "worlddata/store/document.hpp"
#include "worlddata/store/document_registry.hpp"
#include "worlddata/terrain/cover.hpp"
#include "worlddata/terrain/features.hpp"
#include "worlddata/terrain/field.hpp"
#include "worlddata/terrain/queries.hpp"
#include "worlddata/terrain/scatter.hpp"
#include "worlddata/terrain/sculpt.hpp"
#include "worlddata/tiles/admission.hpp"

#include <cmath>

namespace {

using namespace khaoz::worlddata;
using namespace khaoz::worlddata::terrain;

constexpr uint32_t channel_height = KHAOZ_TERRAIN_HEIGHT;
constexpr uint32_t channel_normal = KHAOZ_TERRAIN_NORMAL;
constexpr uint32_t channel_dominant = KHAOZ_TERRAIN_DOMINANT;
constexpr uint32_t channel_weights = KHAOZ_TERRAIN_WEIGHTS;
constexpr uint32_t channel_water = KHAOZ_TERRAIN_WATER_LEVEL;
constexpr uint32_t channel_base = KHAOZ_TERRAIN_BASE_HEIGHT;
constexpr uint32_t all_channels =
    channel_height | channel_normal | channel_dominant | channel_weights | channel_water | channel_base;

template <class Desc> khaoz_status descriptor_status(const Desc* desc) noexcept {
    if (!desc || desc->byte_size != sizeof(*desc))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    return desc->abi_version == khaoz::current_abi_version() ? KHAOZ_OK : KHAOZ_ERROR_UNSUPPORTED;
}

template <class Edit> khaoz_status edit_document(khaoz_worldstore_token token, Edit edit) noexcept {
    return khaoz::abi::guard([&]() -> khaoz_status {
        std::shared_ptr<document> owner;
        if (const auto status = acquire_document(token, owner); status != KHAOZ_OK)
            return status;
        if (owner->hidden_version_waits() || tiles::is_handed_over(*owner->lease_current()))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        try {
            edit(*owner);
            owner->publish();
        } catch (...) {
            owner->discard_drafts();
            throw;
        }
        return KHAOZ_OK;
    });
}

template <bool Leased, class Result, class Sample>
khaoz_status sample_version(khaoz_worldstore_token token, Result& result, Sample sample) noexcept {
    return khaoz::abi::guard([&]() -> khaoz_status {
        if constexpr (Leased) {
            std::shared_ptr<const version> snapshot;
            if (const auto status = acquire_leased_version(token, snapshot); status != KHAOZ_OK)
                return status;
            result = sample(*snapshot);
        } else {
            std::shared_ptr<document> owner;
            if (const auto status = acquire_document(token, owner); status != KHAOZ_OK)
                return status;
            const auto snapshot = owner->lease_current();
            result = sample(*snapshot);
        }
        return KHAOZ_OK;
    });
}

template <class Desc>
khaoz_status scatter_leased(const khaoz::fp::FpScope& scope, khaoz_worldstore_token lease, const Desc* desc,
                            std::span<placement> dst, khaoz_worldstore_change_counts& counts) noexcept {
    if (const auto status = descriptor_status(desc); status != KHAOZ_OK)
        return status;
    return khaoz::abi::guard([&]() -> khaoz_status {
        std::shared_ptr<const version> snapshot;
        if (const auto status = acquire_leased_version(lease, snapshot); status != KHAOZ_OK)
            return status;
        const auto settings = *desc;
        return scatter(scope, *snapshot, settings, dst, counts);
    });
}

template <bool Leased>
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The public C ABI fixes this parameter order.
khaoz_status sample_field_at(khaoz_worldstore_token token, float x, float z, uint32_t channels,
                             khaoz_terrain_field_sample* sample) {
    if (!sample || (channels & ~all_channels) != 0u)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    const khaoz::fp::FpScope scope;
    return sample_version<Leased>(token, *sample, [&](const version& snapshot) {
        field_sample result{};
        if ((channels & (channel_height | channel_base)) != 0u) {
            const auto heights = sample_heights(scope, snapshot, {x, z}, (channels & channel_height) != 0u);
            result.height = heights.composed;
            if ((channels & channel_base) != 0u)
                result.base_height = heights.base;
        }
        if ((channels & channel_normal) != 0u)
            result.normal = sample_normal(scope, snapshot, x, z);
        if ((channels & channel_weights) != 0u)
            result.weights = sample_biomes(scope, snapshot, z);
        else if ((channels & channel_dominant) != 0u)
            result.weights.dominant = sample_biomes(scope, snapshot, z).dominant;
        if ((channels & channel_water) != 0u)
            result.water_level = sample_water_level(snapshot);
        return result;
    });
}

template <bool Leased>
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The public C ABI fixes this parameter order.
khaoz_status ground_at(khaoz_worldstore_token token, float x, float z, float max_slope_radians, uint32_t channels,
                       khaoz_terrain_ground_sample* sample) {
    if (!sample || (channels & ~all_ground_channels) != 0u)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    const khaoz::fp::FpScope scope;
    return sample_version<Leased>(token, *sample, [&](const version& snapshot) {
        return sample_ground(scope, snapshot, x, z, max_slope_radians, channels);
    });
}

template <bool Leased>
khaoz_status raycast_at(khaoz_worldstore_token token, const khaoz_terrain_ray_desc* desc, khaoz_terrain_ray_hit* hit) {
    if (const auto status = descriptor_status(desc); status != KHAOZ_OK)
        return status;
    if (!hit)
        return KHAOZ_ERROR_INVALID_ARGUMENT;

    const khaoz::fp::FpScope scope;
    const auto ray = *desc;
    if (!(ray.step > 0.0f) || std::isnan(ray.max_distance) || ray.bisect_iterations < 0)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    return sample_version<Leased>(token, *hit, [&](const version& snapshot) { return raycast(scope, snapshot, ray); });
}

} // namespace

khaoz_status KHAOZ_CALL khaoz_terrain_set_config(khaoz_worldstore_token token, const khaoz_terrain_config_desc* desc) {
    if (const auto status = descriptor_status(desc); status != KHAOZ_OK)
        return status;
    if (!valid_config(*desc))
        return KHAOZ_ERROR_INVALID_ARGUMENT;

    const khaoz::fp::FpScope scope;
    return edit_document(token, [&](document& owner) { draft_config(scope, owner, *desc); });
}

khaoz_status KHAOZ_CALL khaoz_terrain_patch_sculpt(khaoz_worldstore_token token,
                                                   const khaoz_terrain_sculpt_patch_desc* desc) {
    if (const auto status = descriptor_status(desc); status != KHAOZ_OK)
        return status;
    const khaoz::fp::FpScope scope;
    if (!(desc->cell_size > 0.0f) || !std::isfinite(desc->cell_size) || (desc->removal_count && !desc->removals) ||
        (desc->upsert_count && !desc->upserts))
        return KHAOZ_ERROR_INVALID_ARGUMENT;

    const sculpt_patch patch{
        desc->cell_size, {desc->removals, desc->removal_count}, {desc->upserts, desc->upsert_count}};
    return edit_document(token, [&](document& owner) { draft_sculpt(owner, patch); });
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The public C ABI fixes this parameter order.
khaoz_status KHAOZ_CALL khaoz_terrain_sample_field(khaoz_worldstore_token token, float x, float z, uint32_t channels,
                                                   khaoz_terrain_field_sample* sample) {
    return sample_field_at<false>(token, x, z, channels, sample);
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The public C ABI fixes this parameter order.
khaoz_status KHAOZ_CALL khaoz_terrain_sample_field_lease(khaoz_worldstore_token lease, float x, float z,
                                                         uint32_t channels, khaoz_terrain_field_sample* sample) {
    return sample_field_at<true>(lease, x, z, channels, sample);
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The public C ABI fixes this parameter order.
khaoz_status KHAOZ_CALL khaoz_terrain_ground(khaoz_worldstore_token token, float x, float z, float max_slope_radians,
                                             uint32_t channels, khaoz_terrain_ground_sample* sample) {
    return ground_at<false>(token, x, z, max_slope_radians, channels, sample);
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The public C ABI fixes this parameter order.
khaoz_status KHAOZ_CALL khaoz_terrain_ground_lease(khaoz_worldstore_token lease, float x, float z,
                                                   float max_slope_radians, uint32_t channels,
                                                   khaoz_terrain_ground_sample* sample) {
    return ground_at<true>(lease, x, z, max_slope_radians, channels, sample);
}

khaoz_status KHAOZ_CALL khaoz_terrain_raycast(khaoz_worldstore_token token, const khaoz_terrain_ray_desc* desc,
                                              khaoz_terrain_ray_hit* hit) {
    return raycast_at<false>(token, desc, hit);
}

khaoz_status KHAOZ_CALL khaoz_terrain_raycast_lease(khaoz_worldstore_token lease, const khaoz_terrain_ray_desc* desc,
                                                    khaoz_terrain_ray_hit* hit) {
    return raycast_at<true>(lease, desc, hit);
}

khaoz_status KHAOZ_CALL khaoz_terrain_scatter(khaoz_worldstore_token lease, const khaoz_terrain_scatter_desc* desc,
                                              khaoz_terrain_placement* dst, uint32_t cap,
                                              khaoz_worldstore_change_counts* counts) {
    if (!counts)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    *counts = {};
    if (cap && !dst)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    const khaoz::fp::FpScope scope;
    return scatter_leased(scope, lease, desc, {dst, cap}, *counts);
}

khaoz_status KHAOZ_CALL khaoz_terrain_scatter_companions(khaoz_worldstore_token lease,
                                                         const khaoz_terrain_companion_desc* desc,
                                                         khaoz_terrain_placement* dst, uint32_t cap,
                                                         khaoz_worldstore_change_counts* counts) {
    if (!counts)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    *counts = {};
    if (cap && !dst)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    const khaoz::fp::FpScope scope;
    return scatter_leased(scope, lease, desc, {dst, cap}, *counts);
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The public C ABI fixes this parameter order.
khaoz_status KHAOZ_CALL khaoz_terrain_cover_candidate(int32_t x, int32_t z, int32_t seed, float spacing,
                                                      khaoz_terrain_candidate* candidate) {
    if (!candidate)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    const khaoz::fp::FpScope scope;
    if (!(spacing > 0.0f) || !std::isfinite(spacing))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    *candidate = make_cover_candidate(scope, {x, z, seed}, spacing);
    return KHAOZ_OK;
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The public C ABI fixes this parameter order.
khaoz_status KHAOZ_CALL khaoz_terrain_cover_channel(int32_t x, int32_t z, int32_t seed, int32_t channel, float* value) {
    if (!value || channel < 0 || channel >= cover_channel_count)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    const khaoz::fp::FpScope scope;
    *value = cover_channel(scope, {x, z, seed}, static_cast<uint32_t>(channel));
    return KHAOZ_OK;
}

khaoz_status KHAOZ_CALL khaoz_terrain_cover_decide(const khaoz_terrain_cover_desc* desc,
                                                   const khaoz_terrain_candidate* candidate,
                                                   const khaoz_terrain_cover_surface* surface,
                                                   khaoz_terrain_cover_decision* decision) {
    if (const auto status = descriptor_status(desc); status != KHAOZ_OK)
        return status;
    if (!candidate || !surface || !decision || !desc->model_weights || desc->model_count == 0)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    const khaoz::fp::FpScope scope;
    const auto settings = *desc;
    const auto address = *candidate;
    const auto sample = *surface;
    return khaoz::abi::guard([&] { return decide_cover(scope, settings, address, sample, *decision); });
}

khaoz_status KHAOZ_CALL khaoz_terrain_apply_feature(
    const khaoz_terrain_feature* value, const khaoz_terrain_rim_pass* passes, uint32_t pass_count,
    // NOLINTNEXTLINE(bugprone-easily-swappable-parameters): C ABI order.
    float x, float z, float height, float* result) {
    if (!value || !result || (pass_count && !passes) || !valid_feature(*value, pass_count))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    const khaoz::fp::FpScope scope;
    *result = apply_feature(scope, prepare_feature(scope, *value), {passes, pass_count}, {x, z}, height);
    return KHAOZ_OK;
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The public C ABI fixes this parameter order.
float KHAOZ_CALL khaoz_terrain_sculpt_delta(float fx, float fz, float d00, float d10, float d01, float d11) {
    const khaoz::fp::FpScope scope;
    return interpolate_sculpt(scope, {fx, fz}, {d00, d10, d01, d11});
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The public C ABI fixes this parameter order.
float KHAOZ_CALL khaoz_terrain_smooth_step(float a, float b, float x) {
    const khaoz::fp::FpScope scope;
    return smooth_step(scope, a, b, x);
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The public C ABI fixes this parameter order.
float KHAOZ_CALL khaoz_terrain_hash2(int32_t gx, int32_t gz, int32_t seed) {
    const khaoz::fp::FpScope scope;
    return hash2(scope, gx, gz, seed);
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The public C ABI fixes this parameter order.
float KHAOZ_CALL khaoz_terrain_value_noise(float x, float z, int32_t seed) {
    const khaoz::fp::FpScope scope;
    return value_noise(scope, {x, z}, seed);
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The public C ABI fixes this parameter order.
float KHAOZ_CALL khaoz_terrain_fbm(float x, float z, int32_t seed, int32_t octaves, float lacunarity, float gain) {
    const khaoz::fp::FpScope scope;
    return octave_noise(scope, {x, z}, seed, {octaves, lacunarity, gain}, noise_kind::signed_value);
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The public C ABI fixes this parameter order.
float KHAOZ_CALL khaoz_terrain_turbulence(float x, float z, int32_t seed, int32_t octaves, float lacunarity,
                                          float gain) {
    const khaoz::fp::FpScope scope;
    return octave_noise(scope, {x, z}, seed, {octaves, lacunarity, gain}, noise_kind::turbulence);
}
