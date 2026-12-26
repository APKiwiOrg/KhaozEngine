#include "render/frame_packet.hpp"
#include "render/point_shadow_schedule.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cmath>
#include <span>

namespace khaoz::render {
namespace {

struct light_identity {
    uint32_t index;
    int64_t key;
};

point_shadow_source light(light_identity identity) noexcept {
    point_shadow_source source{identity.index, {}};
    source.light.shadow_key = identity.key;
    source.light.shadow_mode = KHAOZ_RENDER_POINT_SHADOW_STATIC;
    source.light.position_radius[3] = 6;
    return source;
}

} // namespace

TEST_SUITE("RenderPointShadows") {
    TEST_CASE("An incoming key cannot evict an incumbent touched in the current frame") {
        const auto first = light({.index = 0, .key = 14});
        const auto second = light({.index = 1, .key = 36});
        const auto incoming = light({.index = 2, .key = 7});
        point_shadow_slots slots;
        slots.install(2);
        const auto a = make_point_shadow_request(first, {});
        const auto b = make_point_shadow_request(second, {});
        const auto c = make_point_shadow_request(incoming, {});
        REQUIRE(slots.acquire(a, 1) == 0);
        REQUIRE(slots.acquire(b, 1) == 1);
        REQUIRE(slots.touch(a, 2) == 0);
        CHECK(slots.acquire(c, 2) == 1);
        CHECK(slots.touch(b, 2) == -1);
        CHECK(slots.touch(a, 2) == 0);
    }

    TEST_CASE("A never-rendered static row wins the budget ahead of a newly dirty row") {
        std::array sources{light({.index = 0, .key = 36}), light({.index = 1, .key = 14})};
        khaoz_render_point_shadow_settings settings{};
        settings.enabled = 1;
        settings.static_budget = 1;
        point_shadow_history current;
        current.slots.install(2);
        point_shadow_schedule schedule;
        point_shadow_casters casters;
        schedule.prepare(current, {}, settings, sources, casters, 0, {});
        schedule.finish();
        REQUIRE(schedule.rows().size() == 1);
        CHECK(schedule.requests()[schedule.rows().front().request].source->index == 1);

        current = schedule.history();
        sources[1].light.position_radius[0] = 1;
        schedule.prepare(current, {}, settings, sources, casters, 0, {});
        schedule.finish();
        REQUIRE(schedule.rows().size() == 1);
        CHECK(schedule.requests()[schedule.rows().front().request].source->index == 0);
        CHECK(schedule.diagnostics.shadowed_lights == 2);
    }

    TEST_CASE("A cube axis projects into its own atlas cell and preserves packed clearance") {
        const point_shadow_shape shape{
            .center = {2, 3, 4}, .radius = 6, .near_radius = 0.25F, .exclusion = {}, .boxed = false};
        constexpr std::array axes{frame_vec3{1, 0, 0},  frame_vec3{-1, 0, 0}, frame_vec3{0, 1, 0},
                                  frame_vec3{0, -1, 0}, frame_vec3{0, 0, 1},  frame_vec3{0, 0, -1}};
        for (uint32_t face = 0; face < point_shadow_faces; ++face) {
            const auto image = pack_point_shadow_face(shape, {face, 2, 4, 128}, {}, 1.0F, false);
            const auto point = shape.center + axes[face];
            const auto clip = transform({point[0], point[1], point[2], 1}, std::span{image}.first<16>(), false);
            CAPTURE(face);
            REQUIRE(clip[3] == 1.0F);
            CHECK(clip[0] == doctest::Approx(-1.0 + (2.0 * face + 1.0) / point_shadow_faces));
            CHECK(clip[1] == doctest::Approx(-0.25));
            CHECK(image[24] == 0.25F);
            CHECK(image[28] > image[32]);
        }
    }

    TEST_CASE("A raw shadow request uses the settings block even when the cluster view is absent") {
        struct shadow_packet {
            khaoz_render_packet_header header{KHAOZ_RENDER_PACKET_VERSION, sizeof(header), sizeof(shadow_packet), 4};
            std::array<khaoz_render_packet_block, 4> blocks{{
                {KHAOZ_RENDER_BLOCK_FRAME_VIEW, offsetof(shadow_packet, view), sizeof(khaoz_render_frame_view), 1,
                 sizeof(khaoz_render_frame_view), 0},
                {KHAOZ_RENDER_BLOCK_POINT_SHADOW_SETTINGS, offsetof(shadow_packet, settings),
                 sizeof(khaoz_render_point_shadow_settings), 1, sizeof(khaoz_render_point_shadow_settings), 0},
                {KHAOZ_RENDER_BLOCK_POINT_LIGHTS, offsetof(shadow_packet, light), sizeof(khaoz_render_point_light), 1,
                 sizeof(khaoz_render_point_light), 0},
                {KHAOZ_RENDER_BLOCK_REQUIRED_FEATURES, offsetof(shadow_packet, required),
                 sizeof(khaoz_render_required_features), 1, sizeof(khaoz_render_required_features), 0},
            }};
            khaoz_render_frame_view view{};
            khaoz_render_point_shadow_settings settings{};
            khaoz_render_point_light light{};
            khaoz_render_required_features required{};
        } packet;
        packet.light.shadow_mode = KHAOZ_RENDER_POINT_SHADOW_DYNAMIC;
        packet.light.position_radius[3] = 6;
        packet.settings.enabled = 1;
        packet.settings.face_resolution = 64;
        packet.settings.row_floor = 2;
        packet.settings.projection_scale = 1;
        packet.required.bits = UINT64_C(1) << (KHAOZ_RENDER_FEATURE_POINT_SHADOWS - 1U);

        frame_packet decoded{};
        khaoz_render_refusal refusal{};
        prepared_frame frame;
        REQUIRE(read_frame_packet(&packet, sizeof(packet), decoded, refusal));
        decoded.pack(frame, KHAOZ_GPU_BACKEND_VULKAN);
        REQUIRE(frame.images.point_lights.requests.size() == 1);
        CHECK(frame.first_unported_feature() == 0);
        CHECK(frame.images.point_lights.clusters.diagnostics().projection == KHAOZ_RENDER_POINT_CLUSTER_INVALID);

        packet.settings.enabled = 0;
        REQUIRE(read_frame_packet(&packet, sizeof(packet), decoded, refusal));
        decoded.pack(frame, KHAOZ_GPU_BACKEND_VULKAN);
        CHECK(frame.first_unported_feature() == KHAOZ_RENDER_FEATURE_POINT_SHADOWS);
    }
}

} // namespace khaoz::render
