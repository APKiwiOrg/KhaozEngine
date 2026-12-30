#include "common/fp_scope.hpp"
#include "doctest_shared_ptr.hpp"
#include "fp_test_environment.hpp"
#include "khaoz/khaoz_terrain.h"
#include "worlddata/store/document.hpp"
#include "worlddata/store/document_registry.hpp"
#include "worlddata/terrain/features.hpp"
#include "worlddata/terrain/field.hpp"
#include "worldstore_test_document.hpp"

#include <array>
#include <bit>
#include <cmath>
#include <limits>

namespace {

using namespace khaoz::worlddata;

auto bits(float value) { return std::bit_cast<uint32_t>(value); }
float from_bits(uint32_t value) { return std::bit_cast<float>(value); }

void check_normal(terrain::vec3 normal, const std::array<uint32_t, 3>& expected) {
    CHECK(bits(normal.x) == expected[0]);
    CHECK(bits(normal.y) == expected[1]);
    CHECK(bits(normal.z) == expected[2]);
}

struct terrain_document : khaoz::test::OwnedWorldDocument {
    terrain_document() { REQUIRE(acquire_document(token, owner) == KHAOZ_OK); }

    khaoz_terrain_field_sample sample(float x, float z, uint32_t channels = KHAOZ_TERRAIN_HEIGHT) const {
        khaoz_terrain_field_sample result{};
        REQUIRE(khaoz_terrain_sample_field(token, x, z, channels, &result) == KHAOZ_OK);
        return result;
    }

    std::shared_ptr<document> owner;
};

auto flat_config() {
    khaoz_terrain_config_desc desc{};
    desc.byte_size = sizeof(desc);
    desc.abi_version = khaoz_native_abi_version();
    return desc;
}

auto tile_at(khaoz_terrain_tile_coord coord, std::size_t index, float delta) {
    khaoz_terrain_sculpt_tile result{};
    result.tile_x = coord.tile_x;
    result.tile_z = coord.tile_z;
    result.deltas[index] = delta;
    return result;
}

auto patch(float cell_size) {
    khaoz_terrain_sculpt_patch_desc desc{};
    desc.byte_size = sizeof(desc);
    desc.abi_version = khaoz_native_abi_version();
    desc.cell_size = cell_size;
    return desc;
}

constexpr float infinity = std::numeric_limits<float>::infinity();
constexpr uint32_t height_normal = static_cast<uint32_t>(KHAOZ_TERRAIN_HEIGHT) | KHAOZ_TERRAIN_NORMAL;
constexpr uint32_t full_sample =
    height_normal | KHAOZ_TERRAIN_DOMINANT | KHAOZ_TERRAIN_WEIGHTS | KHAOZ_TERRAIN_WATER_LEVEL;
constexpr float field_x = 5.25f;
constexpr float field_z = 0.25f;

constexpr std::array layered_features{
    khaoz_terrain_feature{KHAOZ_TERRAIN_LAKE, {.lake = {0.25f, -0.5f, 6, 4, 0.45f, 1.3f}}},
    khaoz_terrain_feature{KHAOZ_TERRAIN_RIDGE, {.ridge = {0, 0, 3, 4, 8, 2.2f, 1, 3.6f}}},
    khaoz_terrain_feature{KHAOZ_TERRAIN_FLATTEN, {.flatten = {0, 0, 8, 3.5f, 0.55f}}},
    khaoz_terrain_feature{KHAOZ_TERRAIN_RIM, {.rim = {-1, -1, 4, 9, 5, 0.4f, 0.2f, -23, 1, 1}}},
};
constexpr std::array layered_passes{khaoz_terrain_rim_pass{0, 100, 1}, khaoz_terrain_rim_pass{0.45f, 0.3f, 2.5f}};

void set_layered_config(khaoz_worldstore_token token) {
    const std::array bands{
        khaoz_terrain_biome_band{-infinity, 8, 7, 1.25f, 1, {}},
        khaoz_terrain_biome_band{-6, 8, 11, 2.5f, 0, {}},
        khaoz_terrain_biome_band{-6, 8, 15, 0.75f, 0, {}},
        khaoz_terrain_biome_band{20, infinity, 23, 3, 5, {}},
    };
    const auto features = layered_features;
    const auto passes = layered_passes;
    auto desc = flat_config();
    desc.seed = std::numeric_limits<int32_t>::max() - 9;
    desc.detail_octaves = 3;
    desc.water_level = -2.75f;
    desc.biome_blend = 1;
    desc.gentle_frequency = 0.15f;
    desc.gentle_amplitude = 1.75f;
    desc.detail_frequency = 0.28f;
    desc.bands = bands.data();
    desc.band_count = static_cast<uint32_t>(bands.size());
    desc.features = features.data();
    desc.feature_count = static_cast<uint32_t>(features.size());
    desc.passes = passes.data();
    desc.pass_count = static_cast<uint32_t>(passes.size());
    REQUIRE(khaoz_terrain_set_config(token, &desc) == KHAOZ_OK);
}

} // namespace

TEST_SUITE("terrain_field") {
    TEST_CASE("FieldLayersAndBiomeTieMatchExpected") {
        const terrain_document doc;
        set_layered_config(doc.token);
        const auto empty_sculpt = patch(0.5f);
        REQUIRE(khaoz_terrain_patch_sculpt(doc.token, &empty_sculpt) == KHAOZ_OK);

        const auto result = doc.sample(field_x, field_z, full_sample | KHAOZ_TERRAIN_BASE_HEIGHT);
        CHECK(bits(result.height) == 0x40d81ebcu);
        CHECK(result.water_level == -2.75f);
        check_normal(result.normal, {0xbf737d16u, 0x3e895695u, 0x3e1ca833u});
        CHECK(result.weights.dominant == 1);
        CHECK(bits(result.weights.shares[0]) == 0x3f2aaaabu);
        CHECK(bits(result.weights.shares[1]) == 0x3eaaaaabu);
        for (std::size_t i = 2; i < 6; ++i)
            CHECK(result.weights.shares[i] == 0.0f);

        const auto gap = doc.sample(field_x, 14, full_sample);
        CHECK(bits(gap.height) == 0x41ad8f00u);
        CHECK(gap.weights.dominant == 1);
        CHECK(gap.weights.shares[1] == 0.5f);
        CHECK(gap.weights.shares[5] == 0.5f);
        const auto dominant_only = doc.sample(field_x, 14, KHAOZ_TERRAIN_DOMINANT);
        CHECK(dominant_only.weights.dominant == 1);
        CHECK(dominant_only.weights.shares[1] == 0.0f);
        CHECK(dominant_only.height == 0.0f);
        CHECK(dominant_only.water_level == 0.0f);
        CHECK(dominant_only.base_height == 0.0f);

        const auto base_only = doc.sample(field_x, field_z, KHAOZ_TERRAIN_BASE_HEIGHT);
        CHECK(bits(base_only.base_height) == bits(result.base_height));
        CHECK(base_only.height == 0.0f);

        CHECK(bits(khaoz_terrain_smooth_step(-2, 3, 0.25f)) == 0x3ed9ba5du);
        CHECK(bits(khaoz_terrain_hash2(std::numeric_limits<int32_t>::min(), std::numeric_limits<int32_t>::max(),
                                       -77)) == 0xbe1e7034u);
        CHECK(bits(khaoz_terrain_value_noise(-3.125f, 1.375f, -77)) == 0x3e1e0287u);
        CHECK(bits(khaoz_terrain_value_noise(2147483648.0f, 0.375f, -77)) == 0x3f5fadfcu);
        constexpr auto seed = std::numeric_limits<int32_t>::max() - 9;
        CHECK(bits(khaoz_terrain_fbm(-3.125f, 1.375f, seed, 4, 1.7f, 0.55f)) == 0xbf19032fu);
        CHECK(bits(khaoz_terrain_turbulence(-3.125f, 1.375f, seed, 4, 1.7f, 0.55f)) == 0x3f19032fu);

        constexpr auto pass_count = static_cast<uint32_t>(layered_passes.size());
        const std::array expected{0x4098b54eu, 0x40ea7d13u, 0x4093a68eu, 0x41060da4u};
        for (std::size_t i = 0; i < layered_features.size(); ++i) {
            CAPTURE(i);
            float feature_height{};
            REQUIRE(khaoz_terrain_apply_feature(&layered_features[i], layered_passes.data(), pass_count, field_x,
                                                field_z, 7, &feature_height) == KHAOZ_OK);
            CHECK(bits(feature_height) == expected[i]);
        }
        float opposite{};
        REQUIRE(khaoz_terrain_apply_feature(&layered_features.back(), layered_passes.data(), pass_count, -7.25f, -2.25f,
                                            7, &opposite) == KHAOZ_OK);
        CHECK(bits(opposite) == 0x41126338u);

        const khaoz_terrain_feature centred_rim{KHAOZ_TERRAIN_RIM, {.rim = {0, 0, 1, 3, 8, 0.4f, 0.2f, -23, 0, 1}}};
        const std::array centred_passes{khaoz_terrain_rim_pass{}, khaoz_terrain_rim_pass{0, 0, 0.001f}};
        const std::array centreline_expected{0x4135e012u, 0x40e00000u};
        for (std::size_t i = 0; i < centred_passes.size(); ++i) {
            CAPTURE(i);
            float centreline{};
            REQUIRE(khaoz_terrain_apply_feature(&centred_rim, &centred_passes[i], 1, 2, 0, 7, &centreline) == KHAOZ_OK);
            CHECK(bits(centreline) == centreline_expected[i]);
        }

        constexpr float largest = std::numeric_limits<float>::max();
        CHECK(std::isnan(khaoz_terrain_smooth_step(-largest, largest, largest)));
        const khaoz_terrain_feature nan_rim{KHAOZ_TERRAIN_RIM,
                                            {.rim = {0, 0, 1, 3, 8, from_bits(0x7fc12345u), 0.2f, -23, 0, 0}}};
        float nan_ruggedness_height{};
        REQUIRE(khaoz_terrain_apply_feature(&nan_rim, nullptr, 0, 2, 0, 7, &nan_ruggedness_height) == KHAOZ_OK);
        CHECK(bits(nan_ruggedness_height) == 0x41300000u);
        const khaoz::fp::FpScope scope;
        CHECK(bits(terrain::prepare_feature(scope, nan_rim).data.rim.ruggedness) == 0x7fc12345u);
    }

    TEST_CASE("BaseHeightExcludesFeaturesAndSculpt") {
        const terrain_document doc;
        const khaoz_terrain_biome_band band{-infinity, infinity, 1, 0, 0, {}};
        const khaoz_terrain_feature flatten{KHAOZ_TERRAIN_FLATTEN, {.flatten = {0, 0, 2, 8, 0.5f}}};
        auto config = flat_config();
        config.bands = &band;
        config.band_count = 1;
        config.features = &flatten;
        config.feature_count = 1;
        REQUIRE(khaoz_terrain_set_config(doc.token, &config) == KHAOZ_OK);

        const auto tile = tile_at({0, 0}, 0, 33554432.0f);
        auto sculpt = patch(1);
        sculpt.upserts = &tile;
        sculpt.upsert_count = 1;
        REQUIRE(khaoz_terrain_patch_sculpt(doc.token, &sculpt) == KHAOZ_OK);

        const auto sample = doc.sample(0, 0, full_sample | KHAOZ_TERRAIN_BASE_HEIGHT);
        CHECK(sample.base_height == 1.0f);
        CHECK(sample.height == 33554440.0f);
    }

    TEST_CASE("NegativeSculptSeamUsesFourCells") {
        const terrain_document doc;
        const auto config = flat_config();
        REQUIRE(khaoz_terrain_set_config(doc.token, &config) == KHAOZ_OK);
        const std::array tiles{tile_at({-1, -1}, 1023, 1), tile_at({0, -1}, 992, 4), tile_at({-1, 0}, 31, 9),
                               tile_at({0, 0}, 0, 18)};
        auto sculpt = patch(0.5f);
        sculpt.upserts = tiles.data();
        sculpt.upsert_count = static_cast<uint32_t>(tiles.size());
        REQUIRE(khaoz_terrain_patch_sculpt(doc.token, &sculpt) == KHAOZ_OK);

        const auto result = doc.sample(-0.375f, -0.125f, height_normal);
        CHECK(result.height == 8.875f);
        check_normal(result.normal, {0xbf7b2546u, 0x3ddc2eb5u, 0xbe252308u});
        CHECK(khaoz_terrain_sculpt_delta(0.25f, 0.75f, 1, 4, 9, 18) == 8.875f);

        const khaoz_terrain_tile_coord missing{};
        sculpt.upserts = nullptr;
        sculpt.upsert_count = 0;
        sculpt.removals = &missing;
        sculpt.removal_count = 1;
        REQUIRE(khaoz_terrain_patch_sculpt(doc.token, &sculpt) == KHAOZ_OK);
        CHECK(doc.sample(-0.375f, -0.125f).height == 5.5f);

        const std::array extreme{tile_at({-67108864, 0}, 0, 90), tile_at({67108863, 0}, 32, 3)};
        auto wrapped = patch(1.0f);
        wrapped.upserts = extreme.data();
        wrapped.upsert_count = static_cast<uint32_t>(extreme.size());
        REQUIRE(khaoz_terrain_patch_sculpt(doc.token, &wrapped) == KHAOZ_OK);
        CHECK(doc.sample(-0x1p31f, 0).height == 3.0f);
    }

    TEST_CASE("SculptPatchIsAtomicAndRejectLeavesNoDrafts") {
        const terrain_document doc;
        const auto config = flat_config();
        REQUIRE(khaoz_terrain_set_config(doc.token, &config) == KHAOZ_OK);
        std::array tiles{tile_at({0, 0}, 0, 1), tile_at({1, 0}, 0, 2), tile_at({2, 0}, 0, 3)};
        auto sculpt = patch(0.5f);
        sculpt.upserts = tiles.data();
        sculpt.upsert_count = static_cast<uint32_t>(tiles.size());
        REQUIRE(khaoz_terrain_patch_sculpt(doc.token, &sculpt) == KHAOZ_OK);
        const auto old = doc.owner->lease_current();
        tiles[1].deltas[0] = 10;

        const khaoz_terrain_tile_coord untouched{2, 0};
        sculpt.removals = &untouched;
        sculpt.removal_count = 1;
        sculpt.upserts = nullptr;
        REQUIRE(khaoz_terrain_patch_sculpt(doc.token, &sculpt) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(doc.owner->lease_current()->generation() == old->generation());

        const khaoz_terrain_tile_coord replaced{1, 0};
        sculpt.removals = &replaced;
        sculpt.upserts = tiles.data();
        sculpt.upsert_count = 2;
        REQUIRE(khaoz_terrain_patch_sculpt(doc.token, &sculpt) == KHAOZ_OK);
        const auto current = doc.owner->lease_current();
        const auto changes = diff(*old, *current);
        REQUIRE(changes.size() == 1);
        const block_key changed_tile{1, 2, 1, 0, 0};
        CHECK((changes.front().key == changed_tile));
        CHECK(changes.front().kind == change_kind::changed);
        CHECK(changes.front().cause == change_cause::edit);
        CHECK(current->generation() == old->generation() + 1);

        const khaoz::fp::FpScope scope;
        CHECK(terrain::sample_height(scope, *old, 16, 0) == 2.0f);
        CHECK(terrain::sample_height(scope, *current, 16, 0) == 10.0f);
        CHECK(terrain::sample_height(scope, *current, 32, 0) == 3.0f);
    }

    TEST_CASE("NormalizeUsesDotReductionAndComponentDivision") {
        const khaoz::fp::FpScope scope;
        check_normal(terrain::normalize_dotnet({from_bits(0x3f1dd7b0u), 1.0f, from_bits(0xbfee50e6u)}),
                     {0x3e8f6526u, 0x3ee89174u, 0xbf5880b9u});
        check_normal(terrain::normalize_dotnet({-0.0f, 3.0f, -0.0f}), {0x80000000u, 0x3f800000u, 0x80000000u});
    }

    TEST_CASE("FieldRestoresCallerFpEnvironment") {
        const terrain_document layered;
        set_layered_config(layered.token);
        const terrain_document tiny;
        auto desc = flat_config();
        const khaoz_terrain_biome_band band{-infinity, infinity, from_bits(1u), 0, 0, {}};
        desc.bands = &band;
        desc.band_count = 1;
        REQUIRE(khaoz_terrain_set_config(tiny.token, &desc) == KHAOZ_OK);

        const khaoz::test::RestoreFpEnvironment restore;
        khaoz::test::set_upward_with_flush();
        const auto caller = khaoz::test::observe_fp();
        REQUIRE(caller.rounding == FE_UPWARD);
        if constexpr (khaoz::test::can_set_flush_mode)
            REQUIRE(caller.subnormal_input == 0u);
        const int caller_exceptions = khaoz::test::seed_fp_exceptions();

        const auto result = layered.sample(field_x, field_z, height_normal);
        CHECK(bits(result.height) == 0x40d81ebcu);
        check_normal(result.normal, {0xbf737d16u, 0x3e895695u, 0x3e1ca833u});
        CHECK(bits(tiny.sample(0, 0).height) == 1u);
        CHECK(std::fetestexcept(FE_ALL_EXCEPT) == caller_exceptions);
        const auto after = khaoz::test::observe_fp();
        CHECK(after.rounding == caller.rounding);
        CHECK(after.midpoint == caller.midpoint);
        CHECK(after.subnormal_input == caller.subnormal_input);
        CHECK(after.subnormal_output == caller.subnormal_output);
    }
}
