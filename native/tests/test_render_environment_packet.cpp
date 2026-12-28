#include "gpu_test_device.hpp"
#include "khaoz/khaoz_render.h"

#include <array>
#include <cstddef>
#include <cstdint>

namespace {

using khaoz::gpu::test::headless;
using khaoz::gpu::test::ok;

struct environment_packet {
    khaoz_render_packet_header header{KHAOZ_RENDER_PACKET_VERSION, sizeof(header), sizeof(environment_packet), 3};
    std::array<khaoz_render_packet_block, 3> blocks{{
        {KHAOZ_RENDER_BLOCK_FRAME_VIEW, offsetof(environment_packet, view), sizeof(khaoz_render_frame_view), 1,
         sizeof(khaoz_render_frame_view), 0},
        {KHAOZ_RENDER_BLOCK_POST_SETTINGS, offsetof(environment_packet, post), sizeof(khaoz_render_post_settings), 1,
         sizeof(khaoz_render_post_settings), 0},
        {KHAOZ_RENDER_BLOCK_ENVIRONMENT_SETTINGS, offsetof(environment_packet, environment),
         sizeof(khaoz_render_environment_settings), 1, sizeof(khaoz_render_environment_settings), 0},
    }};
    khaoz_render_frame_view view{};
    khaoz_render_post_settings post{};
    khaoz_render_environment_settings environment{};
};

struct renderer_fixture {
    headless device;
    khaoz_renderer_token id{};

    renderer_fixture() {
        const khaoz_render_renderer_desc desc{sizeof(desc),
                                              KHAOZ_RENDER_DESCRIPTOR_VERSION,
                                              device.id,
                                              KHAOZ_GPU_BACKEND_VULKAN,
                                              1,
                                              {KHAOZ_GPU_FORMAT_RGBA8_UNORM},
                                              KHAOZ_RENDER_NO_DEPTH,
                                              1,
                                              0,
                                              0};
        ok(khaoz_render_renderer_create(&desc, &id, nullptr));
    }

    ~renderer_fixture() { khaoz_render_renderer_destroy(id, nullptr); }
};

} // namespace

TEST_SUITE("RenderPacket") {
    TEST_CASE("ImpossibleEnvironmentCountsPreservePreparedUniforms") {
        renderer_fixture renderer;
        environment_packet packet;
        packet.post.background = KHAOZ_RENDER_BACKGROUND_ATMOSPHERE;
        packet.view.internal_width = 96;
        packet.view.internal_height = 64;
        packet.view.projection[0] = 1.0F;
        packet.view.projection[5] = 1.0F;
        packet.view.projection[11] = -1.0F;
        auto& environment = packet.environment;
        environment.flags = KHAOZ_RENDER_ENVIRONMENT_SKY | KHAOZ_RENDER_ENVIRONMENT_ATMOSPHERE;
        environment.disc_count = KHAOZ_RENDER_MAX_SKY_DISCS;
        environment.atmosphere.aerial_shadow_samples = KHAOZ_RENDER_MAX_FOG_SHADOW_SAMPLES;
        environment.sample.sun_direction[1] = 1.0F;
        environment.sample.moon_direction[1] = -1.0F;

        khaoz_render_prepare_results results{};
        khaoz_render_refusal refusal{};
        ok(khaoz_render_prepare(renderer.id, &packet, sizeof(packet), &results, &refusal));

        const auto image = [&](uint32_t kind, uint32_t expected_bytes) {
            std::array<float, 152> lanes{};
            uint32_t size = 0;
            ok(khaoz_render_copy_packed_image(renderer.id, lanes.data(), sizeof(lanes), &size, kind, nullptr));
            REQUIRE(size == expected_bytes);
            return lanes;
        };
        const auto sky = image(KHAOZ_RENDER_IMAGE_SKY, 608);
        const auto atmosphere = image(KHAOZ_RENDER_IMAGE_ATMOSPHERE, 384);
        CHECK(sky[11] == 8.0F);
        CHECK(atmosphere[94] == 16.0F);

        environment.sky_horizon[0] = 0.5F;
        environment.atmosphere.aerial_onset_distance = 9.0F;
        khaoz_render_reason reason{};
        uint32_t maximum{};
        SUBCASE("Nine discs") {
            reason = KHAOZ_RENDER_REASON_ENVIRONMENT_DISC_COUNT;
            maximum = KHAOZ_RENDER_MAX_SKY_DISCS;
            environment.disc_count = maximum + 1;
        }
        SUBCASE("Seventeen fog taps") {
            reason = KHAOZ_RENDER_REASON_ENVIRONMENT_FOG_TAP_COUNT;
            maximum = KHAOZ_RENDER_MAX_FOG_SHADOW_SAMPLES;
            environment.atmosphere.aerial_shadow_samples = maximum + 1;
        }
        REQUIRE(khaoz_render_prepare(renderer.id, &packet, sizeof(packet), &results, &refusal) ==
                KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.renderer == renderer.id);
        CHECK(refusal.reason == reason);
        CHECK(refusal.block_kind == KHAOZ_RENDER_BLOCK_ENVIRONMENT_SETTINGS);
        CHECK(refusal.block_index == 2);
        CHECK(refusal.expected == maximum);
        CHECK(refusal.actual == maximum + 1);
        CHECK(results.block_count == 0);
        uint64_t digest = 1;
        CHECK(khaoz_render_packet_digest(&packet, sizeof(packet), &digest, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(digest == 0);
        CHECK(refusal.reason == reason);
        CHECK(refusal.block_kind == KHAOZ_RENDER_BLOCK_ENVIRONMENT_SETTINGS);
        CHECK(refusal.block_index == 2);
        CHECK(refusal.expected == maximum);
        CHECK(refusal.actual == maximum + 1);
        CHECK(image(KHAOZ_RENDER_IMAGE_SKY, 608) == sky);
        CHECK(image(KHAOZ_RENDER_IMAGE_ATMOSPHERE, 384) == atmosphere);
    }
}
