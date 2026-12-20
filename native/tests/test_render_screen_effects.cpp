#include "render/frame_packet.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cstddef>
#include <cstdint>

namespace khaoz::render {
namespace {

struct effects_packet {
    khaoz_render_packet_header header{KHAOZ_RENDER_PACKET_VERSION, sizeof(header), sizeof(effects_packet), 5};
    std::array<khaoz_render_packet_block, 5> blocks{{
        {KHAOZ_RENDER_BLOCK_FRAME_VIEW, offsetof(effects_packet, view), sizeof(view), 1, sizeof(view), 0},
        {KHAOZ_RENDER_BLOCK_REQUIRED_FEATURES, offsetof(effects_packet, required), sizeof(required), 1,
         sizeof(required), 0},
        {KHAOZ_RENDER_BLOCK_TRANSITION_SETTINGS, offsetof(effects_packet, transition), sizeof(transition), 1,
         sizeof(transition), 0},
        {KHAOZ_RENDER_BLOCK_DISTORTION_SPRITES, offsetof(effects_packet, sprite), sizeof(sprite), 1, sizeof(sprite), 0},
        {KHAOZ_RENDER_BLOCK_DISTORTION_SETTINGS, offsetof(effects_packet, settings), sizeof(settings), 1,
         sizeof(settings), 0},
    }};
    khaoz_render_frame_view view{};
    khaoz_render_required_features required{};
    khaoz_render_transition_settings transition{};
    khaoz_render_distortion_sprite sprite{};
    khaoz_render_distortion_settings settings{};

    uint32_t refusal() const {
        frame_packet packet;
        khaoz_render_refusal error{};
        REQUIRE(read_frame_packet(this, sizeof(effects_packet), packet, error));
        prepared_frame frame;
        packet.pack(frame, KHAOZ_GPU_BACKEND_VULKAN);
        return frame.first_unported_feature();
    }
};

constexpr uint64_t feature_bit(uint32_t id) { return UINT64_C(1) << (id - 1); }

} // namespace

TEST_SUITE("RenderPackers") {
    TEST_CASE("DistortionNeedsBothTheStreamAndAFieldProducer") {
        effects_packet packet;
        packet.required.bits = feature_bit(KHAOZ_RENDER_FEATURE_DISTORTION);
        packet.settings.divisor = 2;
        CHECK(packet.refusal() == 0);
        packet.settings.divisor = 4;
        CHECK(packet.refusal() == 0);
        packet.required.bits |= feature_bit(KHAOZ_RENDER_FEATURE_DISPLAY_BILLBOARDS);
        CHECK(packet.refusal() == KHAOZ_RENDER_FEATURE_DISPLAY_BILLBOARDS);
        packet.required.bits = 0;
        packet.settings.divisor = 3;
        CHECK(packet.refusal() == KHAOZ_RENDER_FEATURE_DISTORTION);
        packet.header.block_count = 4;
        CHECK(packet.refusal() == KHAOZ_RENDER_FEATURE_DISTORTION);
        packet.required.bits = feature_bit(KHAOZ_RENDER_FEATURE_DISTORTION);
        packet.header.block_count = 3;
        CHECK(packet.refusal() == KHAOZ_RENDER_FEATURE_DISTORTION);
    }

    TEST_CASE("OnlyActiveSupportedTransitionStylesSupplyARequiredOverlay") {
        effects_packet packet;
        packet.header.block_count = 3;
        packet.required.bits = feature_bit(KHAOZ_RENDER_FEATURE_TRANSITION);
        CHECK(packet.refusal() == KHAOZ_RENDER_FEATURE_TRANSITION);
        packet.transition.active = 1;
        CHECK(packet.refusal() == 0);
        packet.transition.style = KHAOZ_RENDER_TRANSITION_FROZEN_CROSSFADE;
        CHECK(packet.refusal() == 0);
        packet.required.bits |= feature_bit(KHAOZ_RENDER_FEATURE_PARTICLES);
        CHECK(packet.refusal() == KHAOZ_RENDER_FEATURE_PARTICLES);
        packet.required.bits = 0;
        packet.transition.style = 2;
        CHECK(packet.refusal() == KHAOZ_RENDER_FEATURE_TRANSITION);
    }
}

} // namespace khaoz::render
