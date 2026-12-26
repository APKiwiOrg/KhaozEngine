#include "render/frame_packet.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cstddef>
#include <cstdint>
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
    }
}

} // namespace khaoz::render
