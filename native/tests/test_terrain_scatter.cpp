#include "common/fp_scope.hpp"
#include "fp_test_environment.hpp"
#include "khaoz/khaoz_terrain.h"
#include "worldstore_test_document.hpp"

#include <array>
#include <bit>
#include <cmath>
#include <limits>
#include <span>
#include <utility>

namespace {

struct scatter_terrain : khaoz::test::OwnedWorldDocument {
    scatter_terrain() { set_height(3.0f); }

    void set_height(float height) const {
        constexpr float infinity = std::numeric_limits<float>::infinity();
        const khaoz_terrain_biome_band band{-infinity, infinity, height, 0, 0, {}};
        khaoz_terrain_config_desc config{};
        config.byte_size = sizeof(config);
        config.abi_version = khaoz_native_abi_version();
        config.bands = &band;
        config.band_count = 1;
        REQUIRE(khaoz_terrain_set_config(token, &config) == KHAOZ_OK);
    }
};

class scatter_lease {
  public:
    explicit scatter_lease(const khaoz::test::OwnedWorldDocument& doc) {
        khaoz_worldstore_lease_info info{};
        REQUIRE(khaoz_worldstore_lease_current(doc.token, &info) == KHAOZ_OK);
        token = info.lease;
    }

    ~scatter_lease() { khaoz_worldstore_release_lease(token); }
    scatter_lease(const scatter_lease&) = delete;
    scatter_lease& operator=(const scatter_lease&) = delete;

    khaoz_worldstore_token token{};
};

struct placement_row {
    uint32_t id;
    int32_t variant;
    std::array<uint32_t, 5> bits;
};

void check_placements(std::span<const khaoz_terrain_placement> actual, std::span<const placement_row> expected) {
    REQUIRE(actual.size() == expected.size());
    for (size_t i = 0; i < expected.size(); ++i) {
        CAPTURE(i);
        const auto& prop = actual[i];
        CHECK(prop.id_index == expected[i].id);
        CHECK(prop.variant == expected[i].variant);
        const std::array values{prop.x, prop.y, prop.z, prop.scale, prop.yaw};
        for (size_t channel = 0; channel < values.size(); ++channel) {
            CAPTURE(channel);
            CHECK(std::bit_cast<uint32_t>(values[channel]) == expected[i].bits[channel]);
        }
    }
}

void check_vector_bits(khaoz_terrain_vec3 value, const std::array<uint32_t, 3>& expected) {
    CHECK(std::bit_cast<uint32_t>(value.x) == expected[0]);
    CHECK(std::bit_cast<uint32_t>(value.y) == expected[1]);
    CHECK(std::bit_cast<uint32_t>(value.z) == expected[2]);
}

} // namespace

TEST_SUITE("terrain_scatter") {
    TEST_CASE("ScatterPreservesOrderAndBounds") {
        const scatter_terrain doc;
        const scatter_lease lease(doc);
        constexpr std::array<khaoz_terrain_prop_kind, 5> kinds{{{0, 1}, {1, 2}, {2, 0}, {1, 1}, {3, 1}}};
        constexpr std::array<khaoz_terrain_biome_rule, 2> biomes{{{0, {}, 1, 0, 2}, {0, {}, 0, 0, 1}}};
        constexpr std::array<khaoz_terrain_point, 4> points{{{-3, -3}, {0.75f, -3}, {0.75f, 1}, {-3, 1}}};
        constexpr std::array<khaoz_terrain_area, 3> areas{{
            {KHAOZ_TERRAIN_AREA_DISC, {.disc = {0, -2, 0.5f, 0}}},
            {KHAOZ_TERRAIN_AREA_BOX, {.box = {-3, -3, 0.75f, -1}}},
            {KHAOZ_TERRAIN_AREA_POLYGON, {.polygon = {0, 4, {}}}},
        }};
        constexpr std::array<uint32_t, 1> exclusions{0};
        constexpr std::array<khaoz_terrain_scatter_override, 2> overrides{{{1, 2, 2, 2}, {2, 1, 4, 1}}};

        khaoz_terrain_scatter_desc desc{};
        desc.byte_size = sizeof(desc);
        desc.abi_version = khaoz_native_abi_version();
        desc.seed = -31;
        desc.cell_size = 2;
        desc.jitter = 0.25f;
        desc.scale_min = 0.75f;
        desc.scale_max = 1.5f;
        desc.min_x = -2;
        desc.min_z = -2;
        desc.max_x = 4;
        desc.max_z = 2;
        desc.has_max_height = 1;
        desc.max_height = 3;
        desc.biomes = biomes.data();
        desc.biome_count = static_cast<uint32_t>(biomes.size());
        desc.kinds = kinds.data();
        desc.kind_count = static_cast<uint32_t>(kinds.size());
        desc.points = points.data();
        desc.point_count = static_cast<uint32_t>(points.size());
        desc.areas = areas.data();
        desc.area_count = static_cast<uint32_t>(areas.size());
        desc.exclusions = exclusions.data();
        desc.exclusion_count = static_cast<uint32_t>(exclusions.size());
        desc.overrides = overrides.data();
        desc.override_count = static_cast<uint32_t>(overrides.size());

        constexpr std::array expected{
            placement_row{1, 1, {0xc00225a3u, 0x40400000u, 0xbff5e142u, 0x3fac532cu, 0x3fc9ca62u}},
            placement_row{1, 1, {0x3fe1afaeu, 0x40400000u, 0xbfecbaccu, 0x3f9fc25bu, 0x3fa78dbdu}},
            placement_row{3, 0, {0xc000c3d3u, 0x40400000u, 0xbbee0d20u, 0x3f4f791eu, 0x404b892bu}},
            placement_row{3, 0, {0xbe52182eu, 0x40400000u, 0x3d1f56b8u, 0x3f58387au, 0x3f120dc7u}},
            placement_row{0, 0, {0x400f75d6u, 0x40400000u, 0x3e729064u, 0x3f8459c5u, 0x40bfa26du}},
        };

        khaoz_worldstore_change_counts counts{};
        REQUIRE(khaoz_terrain_scatter(lease.token, &desc, nullptr, 0, &counts) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        CHECK(counts.required == expected.size());
        CHECK(counts.written == 0);
        doc.set_height(4.0f);

        constexpr placement_row untouched{99, -1, {0, 0, 0, 0, 0}};
        std::array<khaoz_terrain_placement, expected.size()> placements{};
        placements.fill({untouched.id, 0, 0, 0, 0, 0, untouched.variant});
        REQUIRE(khaoz_terrain_scatter(lease.token, &desc, placements.data(), 4, &counts) ==
                KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        CHECK(counts.required == expected.size());
        CHECK(counts.written == 0);
        std::array<placement_row, expected.size()> untouched_rows{};
        untouched_rows.fill(untouched);
        check_placements(placements, untouched_rows);

        REQUIRE(khaoz_terrain_scatter(lease.token, &desc, placements.data(), static_cast<uint32_t>(placements.size()),
                                      &counts) == KHAOZ_OK);
        CHECK(counts.required == expected.size());
        CHECK(counts.written == expected.size());
        check_placements(placements, expected);

        desc.max_x = 0;
        REQUIRE(khaoz_terrain_scatter(lease.token, &desc, placements.data(), static_cast<uint32_t>(placements.size()),
                                      &counts) == KHAOZ_OK);
        REQUIRE(counts.written == 2);
        const std::array left{expected[0], expected[2]};
        check_placements(std::span{placements}.first(counts.written), left);

        desc.min_x = 0;
        desc.max_x = 4;
        REQUIRE(khaoz_terrain_scatter(lease.token, &desc, placements.data(), static_cast<uint32_t>(placements.size()),
                                      &counts) == KHAOZ_OK);
        REQUIRE(counts.written == 3);
        const std::array right{expected[1], expected[3], expected[4]};
        check_placements(std::span{placements}.first(counts.written), right);

        const scatter_lease updated(doc);
        REQUIRE(khaoz_terrain_scatter(updated.token, &desc, nullptr, 0, &counts) == KHAOZ_OK);
        CHECK(counts.required == 0);
        CHECK(counts.written == 0);

        const khaoz::test::OwnedWorldDocument meadow;
        const scatter_lease meadow_lease(meadow);
        constexpr khaoz_terrain_biome_rule meadow_rule{0, {}, 1, 0, 1};
        khaoz_terrain_scatter_desc boundary{};
        boundary.byte_size = sizeof(boundary);
        boundary.abi_version = khaoz_native_abi_version();
        boundary.seed = -31;
        boundary.scale_min = 0.75f;
        boundary.scale_max = 1.5f;
        boundary.max_z = 1;
        boundary.biomes = &meadow_rule;
        boundary.biome_count = 1;
        boundary.kinds = kinds.data();
        boundary.kind_count = 1;
        struct cell_window {
            float cell_size;
            float max_x;
        };
        constexpr std::array windows{
            cell_window{std::numeric_limits<float>::quiet_NaN(), 1.0f},
            cell_window{std::numeric_limits<float>::infinity(), 0.0f},
        };
        for (const auto& window : windows) {
            CAPTURE(window.cell_size);
            CAPTURE(window.max_x);
            boundary.cell_size = window.cell_size;
            boundary.max_x = window.max_x;
            khaoz_terrain_placement placement{};
            CHECK(khaoz_terrain_scatter(meadow_lease.token, &boundary, &placement, 1, &counts) == KHAOZ_OK);
            CHECK(counts.required == 1);
            CHECK(counts.written == 1);
            if (counts.written == 1) {
                CHECK(placement.id_index == 0);
                CHECK(placement.variant == 0);
                CHECK(std::isnan(placement.x));
                CHECK(std::isnan(placement.y));
                CHECK(std::isnan(placement.z));
                CHECK(std::bit_cast<uint32_t>(placement.scale) == 0x3f58387au);
                CHECK(std::bit_cast<uint32_t>(placement.yaw) == 0x3f120dc7u);
            }
        }

        constexpr khaoz_terrain_area containing_box{KHAOZ_TERRAIN_AREA_BOX, {.box = {-1, -1, 1, 1}}};
        constexpr khaoz_terrain_scatter_override density_override{0, 2, 0, 0};
        boundary.seed = -508609828;
        boundary.cell_size = 1;
        boundary.max_x = 1;
        boundary.areas = &containing_box;
        boundary.area_count = 1;
        boundary.overrides = &density_override;
        boundary.override_count = 1;
        CHECK(khaoz_terrain_scatter(lease.token, &boundary, placements.data(), static_cast<uint32_t>(placements.size()),
                                    &counts) == KHAOZ_OK);
        CHECK(counts.required == 0);
        CHECK(counts.written == 0);
    }

    TEST_CASE("CompanionsUseHostCoordinates") {
        const scatter_terrain doc;
        const scatter_lease lease(doc);
        constexpr std::array<khaoz_terrain_placement, 3> hosts{{
            {0, 0.125f, 90, -0.125f, 8, 2, 9},
            {1, 3, 90, -3, 1, 0, 0},
            {0, 0.375f, -90, -0.375f, 0.5f, 4, 7},
        }};
        constexpr std::array<uint32_t, 1> host_ids{0};
        constexpr std::array<khaoz_terrain_prop_kind, 2> kinds{{{2, 1}, {0, 2}}};
        khaoz_terrain_companion_desc desc{};
        desc.byte_size = sizeof(desc);
        desc.abi_version = khaoz_native_abi_version();
        desc.seed = -57;
        desc.count_min = 2;
        desc.count_max = 3;
        desc.radius_min = 0.5f;
        desc.radius_max = 1.5f;
        desc.scale_min = 0.75f;
        desc.scale_max = 1.5f;
        desc.max_height = 3;
        desc.has_max_height = 1;
        desc.hosts = hosts.data();
        desc.host_count = static_cast<uint32_t>(hosts.size());
        desc.host_ids = host_ids.data();
        desc.host_id_count = static_cast<uint32_t>(host_ids.size());
        desc.kinds = kinds.data();
        desc.kind_count = static_cast<uint32_t>(kinds.size());

        constexpr std::array expected{
            placement_row{0, 1, {0xbf33c2bbu, 0x40400000u, 0x3f551bbfu, 0x3fb31587u, 0x40be0f6bu}},
            placement_row{0, 1, {0xbd62c644u, 0x40400000u, 0x3f8fffa6u, 0x3fbe594du, 0x3f03f721u}},
            placement_row{0, 1, {0xbf5b19fcu, 0x40400000u, 0xbf4714a6u, 0x3f81da03u, 0x40bc4f2cu}},
            placement_row{0, 1, {0x3f8e3bfau, 0x40400000u, 0xbd8d7a18u, 0x3f98c608u, 0x3ddcbde4u}},
            placement_row{0, 1, {0x3f4ebef0u, 0x40400000u, 0xbfdf8985u, 0x3fbff69cu, 0x3fb65ee7u}},
        };

        std::array<khaoz_terrain_placement, expected.size()> placements{};
        khaoz_worldstore_change_counts counts{};
        const khaoz::test::RestoreFpEnvironment restore;
        khaoz::test::set_upward_with_flush();
        const int caller_exceptions = khaoz::test::seed_fp_exceptions();
        REQUIRE(khaoz_terrain_scatter_companions(lease.token, &desc, placements.data(),
                                                 static_cast<uint32_t>(placements.size()), &counts) == KHAOZ_OK);
        CHECK(counts.required == expected.size());
        CHECK(counts.written == expected.size());
        check_placements(placements, expected);
        CHECK(std::fegetround() == FE_UPWARD);
        CHECK(std::fetestexcept(FE_ALL_EXCEPT) == caller_exceptions);

        desc.hosts = &hosts.back();
        desc.host_count = 1;
        REQUIRE(khaoz_terrain_scatter_companions(lease.token, &desc, placements.data(), 3, &counts) == KHAOZ_OK);
        REQUIRE(counts.written == 3);
        check_placements(std::span{placements}.first(3), std::span{expected}.last(3));

        placements.fill({});
        REQUIRE(khaoz_terrain_scatter_companions(lease.token, &desc, placements.data(), 2, &counts) ==
                KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        CHECK(counts.required == 3);
        CHECK(counts.written == 0);
        check_placements(placements, std::array<placement_row, expected.size()>{});

        desc.count_min = 4;
        REQUIRE(khaoz_terrain_scatter_companions(lease.token, &desc, nullptr, 0, &counts) == KHAOZ_OK);
        CHECK(counts.required == 0);
        CHECK(counts.written == 0);
    }

    TEST_CASE("CoverDecisionUsesExactChannelBits") {
        constexpr int32_t x = -5;
        constexpr int32_t z = 9;
        constexpr int32_t seed = -71;
        constexpr std::array<uint32_t, 7> channels{0x3f7fb610u, 0x3da8e950u, 0x3f31e789u, 0x3ef4ce24u,
                                                   0x3f17350bu, 0x3f252bbbu, 0x3c84c2c0u};
        for (size_t i = 0; i < channels.size(); ++i) {
            CAPTURE(i);
            float value{};
            REQUIRE(khaoz_terrain_cover_channel(x, z, seed, static_cast<int32_t>(i), &value) == KHAOZ_OK);
            CHECK(std::bit_cast<uint32_t>(value) == channels[i]);
        }

        khaoz_terrain_candidate candidate{};
        REQUIRE(khaoz_terrain_cover_candidate(x, z, seed, 1.25f, &candidate) == KHAOZ_OK);
        CHECK(candidate.x == x);
        CHECK(candidate.z == z);
        CHECK(candidate.seed == seed);
        CHECK(std::bit_cast<uint32_t>(candidate.jitter_x) == channels[0]);
        CHECK(std::bit_cast<uint32_t>(candidate.jitter_z) == channels[1]);
        CHECK(std::bit_cast<uint32_t>(candidate.world_x) == 0xc0b40b8eu);
        CHECK(std::bit_cast<uint32_t>(candidate.world_z) == 0x412ba648u);

        constexpr std::array weights{1.0f, 3.0f, 2.0f};
        const khaoz_terrain_cover_desc desc{sizeof(desc),
                                            khaoz_native_abi_version(),
                                            0.75f,
                                            1.5f,
                                            0.375f,
                                            6.0f,
                                            weights.data(),
                                            static_cast<uint32_t>(weights.size()),
                                            0};
        khaoz_terrain_cover_surface surface{0, {}, 3, 0, {2, 3, -4}};
        khaoz_terrain_cover_decision decision{};
        REQUIRE(khaoz_terrain_cover_decide(&desc, &candidate, &surface, &decision) == KHAOZ_OK);
        CHECK(decision.kind == KHAOZ_TERRAIN_COVER_OUTSIDE_SURFACE);
        CHECK(decision.evaluated_channels == 0u);

        surface.present = 1;
        REQUIRE(khaoz_terrain_cover_decide(&desc, &candidate, &surface, &decision) == KHAOZ_OK);
        CHECK(decision.kind == KHAOZ_TERRAIN_COVER_ZERO_DENSITY);
        CHECK(decision.evaluated_channels == 0u);

        surface.density = std::bit_cast<float>(channels[2]);
        REQUIRE(khaoz_terrain_cover_decide(&desc, &candidate, &surface, &decision) == KHAOZ_OK);
        CHECK(decision.kind == KHAOZ_TERRAIN_COVER_DENSITY_REJECTED);
        CHECK(decision.evaluated_channels == 0x04u);

        surface.density = 1;
        REQUIRE(khaoz_terrain_cover_decide(&desc, &candidate, &surface, &decision) == KHAOZ_OK);
        CHECK(decision.kind == KHAOZ_TERRAIN_COVER_ACCEPTED);
        CHECK(decision.evaluated_channels == 0x7cu);
        CHECK(decision.model_index == 1);
        check_vector_bits(decision.normal, {0x3ebe26ebu, 0x3f0e9d31u, 0xbf3e26ebu});
        check_vector_bits(decision.position, {0xc0af96a4u, 0x404d5ebdu, 0x4127315eu});
        CHECK(std::bit_cast<uint32_t>(decision.scale) == 0x3f98b3e4u);
        CHECK(std::bit_cast<uint32_t>(decision.yaw) == 0x4081b991u);
        CHECK(std::bit_cast<uint32_t>(decision.rank) == channels[6]);

        // The weights lie in the memory of the caller, who can name none.
        for (const auto& [listed, count] :
             std::array<std::pair<const float*, uint32_t>, 3>{{{nullptr, 0}, {weights.data(), 0}, {nullptr, 3}}}) {
            CAPTURE(count);
            auto unlisted = desc;
            unlisted.model_weights = listed;
            unlisted.model_count = count;
            CHECK(khaoz_terrain_cover_decide(&unlisted, &candidate, &surface, &decision) ==
                  KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(decision.model_index == 1);
        }

        surface.density = 0;
        surface.normal.y = 0;
        CHECK(khaoz_terrain_cover_decide(&desc, &candidate, &surface, &decision) == KHAOZ_ERROR_INVALID_ARGUMENT);
    }
}
