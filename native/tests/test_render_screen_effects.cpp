#include "render/frame_packet.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cstddef>
#include <cstdint>
#include <span>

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

struct history_packet {
    khaoz_render_packet_header header{KHAOZ_RENDER_PACKET_VERSION, sizeof(header), sizeof(history_packet), 3};
    std::array<khaoz_render_packet_block, 3> blocks{{
        {KHAOZ_RENDER_BLOCK_FRAME_VIEW, offsetof(history_packet, view), sizeof(view), 1, sizeof(view), 0},
        {KHAOZ_RENDER_BLOCK_POST_SETTINGS, offsetof(history_packet, post), sizeof(post), 1, sizeof(post), 0},
        {KHAOZ_RENDER_BLOCK_TRANSITION_SETTINGS, offsetof(history_packet, transition), sizeof(transition), 1,
         sizeof(transition), 0},
    }};
    khaoz_render_frame_view view{};
    khaoz_render_post_settings post{};
    khaoz_render_transition_settings transition{};
};

struct crossfade_frames {
    history_packet packet;
    prepared_frame_storage storage;

    crossfade_frames() {
        packet.view.internal_width = 32;
        packet.view.internal_height = 32;
    }

    void prepare() {
        frame_packet parsed;
        khaoz_render_refusal error{};
        REQUIRE(read_frame_packet(&packet, sizeof(packet), parsed, error));
        storage.prepare(parsed, KHAOZ_GPU_BACKEND_VULKAN);
    }

    void record() {
        prepare();
        storage.note_recorded();
    }

    void begin_crossfade() {
        packet.transition.active = 1;
        packet.transition.style = KHAOZ_RENDER_TRANSITION_FROZEN_CROSSFADE;
        packet.transition.cover = 1.0F;
        ++packet.transition.reset_generation;
    }

    std::size_t overlay(khaoz_render_image_kind kind) const {
        std::span<const std::byte> bytes;
        REQUIRE(storage.current().images.transition.image(kind, bytes));
        return bytes.size();
    }

    bool draws_the_origin() const { return overlay(KHAOZ_RENDER_IMAGE_TRANSITION_CROSSFADE) != 0; }
    bool draws_the_fallback() const { return overlay(KHAOZ_RENDER_IMAGE_TRANSITION_SOLID) != 0; }
};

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

    TEST_CASE("APreparedTargetChangeEndsTheCrossfadeHistoryWithoutARecord") {
        crossfade_frames frames;
        frames.record();

        SUBCASE("A dropped target change before the rising edge") {
            frames.packet.post.flags = KHAOZ_RENDER_POST_BLOOM;
            frames.prepare();
            frames.packet.post.flags = 0;
            frames.begin_crossfade();
            frames.record();
            CHECK_FALSE(frames.draws_the_origin());
            CHECK(frames.draws_the_fallback());

            frames.begin_crossfade();
            frames.prepare();
            CHECK(frames.draws_the_origin());
        }

        SUBCASE("A dropped resize during the crossfade") {
            frames.begin_crossfade();
            frames.record();
            frames.prepare();
            frames.prepare();
            CHECK(frames.draws_the_origin());

            frames.packet.view.internal_width = 40;
            frames.prepare();
            frames.packet.view.internal_width = 32;
            frames.prepare();
            CHECK_FALSE(frames.draws_the_origin());
            CHECK(frames.draws_the_fallback());
        }
    }
}

} // namespace khaoz::render
