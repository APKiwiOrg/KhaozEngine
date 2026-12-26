#include "render/frame_packet.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <bit>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <span>

namespace khaoz::render {
namespace {

template <uint32_t Count> struct particle_packet {
    khaoz_render_packet_header header{KHAOZ_RENDER_PACKET_VERSION, sizeof(header), sizeof(particle_packet), 3};
    std::array<khaoz_render_packet_block, 3> blocks{{
        {KHAOZ_RENDER_BLOCK_FRAME_VIEW, offsetof(particle_packet, view), sizeof(view), 1, sizeof(view), 0},
        {KHAOZ_RENDER_BLOCK_EFFECT_SETTINGS, offsetof(particle_packet, settings), sizeof(settings), 1, sizeof(settings),
         0},
        {KHAOZ_RENDER_BLOCK_PARTICLES, offsetof(particle_packet, rows), sizeof(rows), Count,
         sizeof(khaoz_render_particle), 0},
    }};
    alignas(KHAOZ_RENDER_PACKET_ALIGNMENT) khaoz_render_frame_view view{};
    alignas(KHAOZ_RENDER_PACKET_ALIGNMENT) khaoz_render_effect_settings settings{};
    alignas(KHAOZ_RENDER_PACKET_ALIGNMENT) std::array<khaoz_render_particle, Count> rows{};
};

} // namespace

TEST_SUITE("RenderPackers") {
    TEST_CASE("ParticleFlipLanesMatchManagedAcrossGridAndFrameBoundaries") {
        constexpr uint32_t loop = KHAOZ_RENDER_PARTICLE_LOOP;
        constexpr uint32_t flip_u = KHAOZ_RENDER_PARTICLE_FLIP_U;
        constexpr uint32_t flip_v = KHAOZ_RENDER_PARTICLE_FLIP_V;
        constexpr uint32_t unit = 16384u;
        constexpr uint32_t flips = 4194304u + 8388608u;
        struct sample {
            uint32_t columns, rows, flags, motion;
            float frame, strength;
            std::array<float, 4> expected;
        };
        constexpr auto nan = std::numeric_limits<float>::quiet_NaN();
        constexpr auto inf = std::numeric_limits<float>::infinity();
        constexpr std::array samples{
            sample{4,
                   2,
                   loop | flip_u | flip_v,
                   2,
                   -0.25F,
                   2.5F / 64.0F,
                   {7.0F, 0.0F, 0.75F, 4 + 2 * 128 + 2 * unit + flips}},
            sample{4,
                   2,
                   loop,
                   2,
                   -std::numeric_limits<float>::epsilon() / 2.0F,
                   3.5F / 64.0F,
                   {0.0F, 1.0F, 8.0F, 4 + 2 * 128 + 4 * unit}},
            sample{2, 3, 0, 2, 9.0F, 8.0F, {5.0F, 5.0F, 0.0F, 2 + 3 * 128 + 255 * unit}},
            sample{1, 1, loop, 0, 0.4F, 4.0F, {0.0F, 0.0F, 0.0F, 129.0F}},
            sample{129, 128, 0, 0, 130.25F, 1.0F, {130.0F, 131.0F, 0.25F, 16383.0F}},
            sample{2, 2, 0, 2, -0.5F, -0.05F, {0.0F, 1.0F, 0.0F, 258.0F}},
            sample{2, 2, loop, 2, inf, nan, {0.0F, 1.0F, nan, 258.0F}},
            sample{2, 2, 0, 0, nan, 0.0F, {0.0F, 1.0F, nan, 258.0F}},
        };
        particle_packet<1> fixture;
        auto& row = fixture.rows.front();
        row.atlas_key = 1;
        frame_packet packet;
        khaoz_render_refusal refusal{};
        prepared_frame prepared;
        for (const auto& input : samples) {
            CAPTURE(input.frame);
            CAPTURE(input.strength);
            row.columns = input.columns;
            row.rows = input.rows;
            row.flags = input.flags;
            row.motion_key = input.motion;
            row.frame = input.frame;
            row.motion_strength = input.strength;
            REQUIRE(read_frame_packet(&fixture, sizeof(fixture), packet, refusal));
            packet.pack(prepared, KHAOZ_GPU_BACKEND_VULKAN);
            REQUIRE(prepared.images.particles.instances.size() == 1);
            const auto lanes = std::span{prepared.images.particles.instances.front()}.last<4>();
            CHECK(std::ranges::equal(lanes, input.expected, [](float actual, float expected) {
                return std::isnan(expected) ? std::isnan(actual)
                                            : std::bit_cast<uint32_t>(actual) == std::bit_cast<uint32_t>(expected);
            }));
        }
    }

    TEST_CASE("ParticlePacketRejectsWrongStrideTextureKindOrGridAtItsRow") {
        particle_packet<2> fixture;
        auto& row = fixture.rows.back();
        row.atlas_key = 5;
        row.columns = row.rows = 2;
        frame_packet packet;
        khaoz_render_refusal refusal{};
        REQUIRE(read_frame_packet(&fixture, sizeof(fixture), packet, refusal));
        SUBCASE("a row stride is too short") {
            --fixture.blocks.back().stride;
            CHECK_FALSE(read_frame_packet(&fixture, sizeof(fixture), packet, refusal));
            CHECK(refusal.reason == KHAOZ_RENDER_REASON_BLOCK_STRIDE);
            CHECK(refusal.expected == sizeof(row));
            CHECK(refusal.actual == sizeof(row) - 1);
        }
        SUBCASE("a motion key carries a mesh generation") {
            row.motion_key = (UINT64_C(1) << 32u) | 7u;
            CHECK_FALSE(read_frame_packet(&fixture, sizeof(fixture), packet, refusal));
            CHECK(refusal.reason == KHAOZ_RENDER_REASON_PARTICLE_TEXTURE_KEY);
            CHECK(refusal.expected == std::numeric_limits<uint32_t>::max());
            CHECK(refusal.actual == row.motion_key);
            CHECK(refusal.descriptor_value == 1);
        }
        SUBCASE("a motion key has no atlas") {
            row.atlas_key = 0;
            row.motion_key = 7;
            CHECK_FALSE(read_frame_packet(&fixture, sizeof(fixture), packet, refusal));
            CHECK(refusal.reason == KHAOZ_RENDER_REASON_PARTICLE_TEXTURE_KEY);
            CHECK(refusal.expected == 0);
            CHECK(refusal.actual == 7);
            CHECK(refusal.descriptor_value == 1);
        }
        SUBCASE("an active grid has no rows") {
            row.rows = 0;
            CHECK_FALSE(read_frame_packet(&fixture, sizeof(fixture), packet, refusal));
            CHECK(refusal.reason == KHAOZ_RENDER_REASON_PARTICLE_GRID);
            CHECK(refusal.expected == 1);
            CHECK(refusal.actual == 0);
            CHECK(refusal.descriptor_value == 1);
        }
        CHECK(refusal.block_kind == KHAOZ_RENDER_BLOCK_PARTICLES);
        CHECK(refusal.block_index == 2);
    }

    TEST_CASE("ParticleRowsSortBeforeRebasingAndMakeOneProceduralRun") {
        particle_packet<3> fixture;
        fixture.settings.camera_forward[0] = 1.0F;
        fixture.settings.particle_right[1] = 1.0F;
        fixture.settings.particle_up[2] = 1.0F;
        fixture.settings.particle_inverse_raster[8] = 0.75F;
        fixture.settings.particle_soft_fade = -1.0F;
        fixture.view.camera_position[0] = 262144.0F;
        fixture.view.render_origin[0] = 262144.0F;
        fixture.view.effect_time_seconds = 0.5F;
        fixture.rows[0].center[0] = 262144.25F;
        fixture.rows[1].center[0] = fixture.rows[2].center[0] = 262144.5F;
        fixture.rows[0].color[0] = 0.125F;
        fixture.rows[1].color[0] = 0.25F;
        fixture.rows[2].color[0] = 0.5F;
        fixture.rows[1].flags = KHAOZ_RENDER_PARTICLE_ADDITIVE;

        frame_packet packet;
        khaoz_render_refusal refusal{};
        REQUIRE(read_frame_packet(&fixture, sizeof(fixture), packet, refusal));
        prepared_frame prepared;
        packet.pack(prepared, KHAOZ_GPU_BACKEND_VULKAN);
        CHECK(prepared.first_unported_feature() == 0);
        const auto& particles = prepared.images.particles;
        REQUIRE(particles.instances.size() == fixture.rows.size());
        REQUIRE(particles.runs.size() == 1);
        CHECK(particles.runs.front().first_instance == 0);
        CHECK(particles.runs.front().instance_count == fixture.rows.size());
        CHECK(particles.instances[0][0] == 0.5F);
        CHECK(particles.instances[0][8] == fixture.rows[1].color[0]);
        CHECK(particles.instances[1][8] == fixture.rows[2].color[0]);
        CHECK(particles.instances[2][0] == 0.25F);
        CHECK(particles.instances[2][8] == fixture.rows[0].color[0]);
        CHECK(particles.instances[0][17] == 1.0F);
        CHECK(particles.instances[1][19] == 1.0F);
        CHECK(particles.frame[24] == fixture.settings.particle_inverse_raster[8]);
        CHECK(particles.frame[33] == fixture.settings.particle_right[1]);
        CHECK(particles.frame[38] == fixture.settings.particle_up[2]);
        CHECK(particles.frame[43] == fixture.view.effect_time_seconds);
        CHECK(particles.frame[44] == 0.0F);

        fixture.view.camera_position[0] = 0.0F;
        fixture.view.render_origin[0] = 16777216.0F;
        fixture.rows[0].center[0] = 0.125F;
        fixture.rows[1].center[0] = fixture.rows[2].center[0] = 0.25F;
        REQUIRE(read_frame_packet(&fixture, sizeof(fixture), packet, refusal));
        packet.pack(prepared, KHAOZ_GPU_BACKEND_VULKAN);
        REQUIRE(particles.instances.size() == fixture.rows.size());
        CHECK(particles.instances[0][0] == particles.instances[2][0]);
        CHECK(particles.instances[0][8] == fixture.rows[1].color[0]);

        // Managed's float sort puts a NaN depth first.
        fixture.rows[2].center[0] = std::numeric_limits<float>::quiet_NaN();
        REQUIRE(read_frame_packet(&fixture, sizeof(fixture), packet, refusal));
        packet.pack(prepared, KHAOZ_GPU_BACKEND_VULKAN);
        REQUIRE(particles.instances.size() == fixture.rows.size());
        CHECK(particles.instances[0][8] == fixture.rows[2].color[0]);
    }
}

} // namespace khaoz::render
