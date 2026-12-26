#include "render/frame_packet.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cstddef>
#include <cstdint>
#include <span>
#include <string>
#include <string_view>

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
    khaoz_render_packet_header header{KHAOZ_RENDER_PACKET_VERSION, sizeof(header), sizeof(history_packet), 6};
    std::array<khaoz_render_packet_block, 6> blocks{{
        {KHAOZ_RENDER_BLOCK_FRAME_VIEW, offsetof(history_packet, view), sizeof(view), 1, sizeof(view), 0},
        {KHAOZ_RENDER_BLOCK_POST_SETTINGS, offsetof(history_packet, post), sizeof(post), 1, sizeof(post), 0},
        {KHAOZ_RENDER_BLOCK_QUALITY_SETTINGS, offsetof(history_packet, quality), sizeof(quality), 1, sizeof(quality),
         0},
        {KHAOZ_RENDER_BLOCK_REQUIRED_FEATURES, offsetof(history_packet, required), sizeof(required), 1,
         sizeof(required), 0},
        {KHAOZ_RENDER_BLOCK_TRANSITION_SETTINGS, offsetof(history_packet, transition), sizeof(transition), 1,
         sizeof(transition), 0},
        {KHAOZ_RENDER_BLOCK_TEMPORAL_RESOLVE_SETTINGS, offsetof(history_packet, resolve), sizeof(resolve), 1,
         sizeof(resolve), 0},
    }};
    khaoz_render_frame_view view{};
    khaoz_render_post_settings post{};
    khaoz_render_quality_settings quality{};
    khaoz_render_required_features required{};
    khaoz_render_transition_settings transition{};
    khaoz_render_temporal_resolve_settings resolve{};
};

struct bloom_frame {
    bool resolves;
    bool bloom;
    bool internal_bloom;
};

struct bloom_change {
    std::string_view name;
    bloom_frame before;
    bloom_frame after;
    bool keeps_color;
};

// Managed keeps the scene color across a bloom switch while a frame resolves, and otherwise compares what it allocated.
constexpr std::array bloom_changes{
    bloom_change{"switched while resolving", {true, false, false}, {true, true, false}, true},
    bloom_change{"resolve turned on", {false, true, true}, {true, true, false}, true},
    bloom_change{"resolve turned off", {true, true, false}, {false, true, true}, false},
    bloom_change{"resolve turned off after a later view", {true, true, true}, {false, true, true}, true},
    bloom_change{"switched without a resolve", {false, false, false}, {false, true, true}, false},
};

struct key_input {
    std::string_view name;
    void (*change)(history_packet&);
    bool ends_snapshot;
};

constexpr std::array key_inputs{
    key_input{"width", [](history_packet& packet) { packet.view.internal_width = 40; }, true},
    key_input{"height", [](history_packet& packet) { packet.view.internal_height = 40; }, true},
    key_input{"color format", [](history_packet& packet) { packet.post.flags |= KHAOZ_RENDER_POST_HDR; }, true},
    key_input{"sample count", [](history_packet& packet) { packet.quality.sample_count = 4; }, false},
    key_input{"mip allocation",
              [](history_packet& packet) { packet.quality.flags |= KHAOZ_RENDER_QUALITY_MIP_DOWNSAMPLE; }, false},
    key_input{"bloom allocation", [](history_packet& packet) { packet.post.flags |= KHAOZ_RENDER_POST_BLOOM; }, false},
    key_input{"motion attachment",
              [](history_packet& packet) { packet.required.bits |= feature_bit(KHAOZ_RENDER_FEATURE_TEMPORAL); },
              false},
    key_input{"lit visibility attachment",
              [](history_packet& packet) { packet.required.bits |= feature_bit(KHAOZ_RENDER_FEATURE_LIT_VISIBILITY); },
              false},
};

struct crossfade_frames {
    history_packet packet;
    prepared_frame_storage storage;
    int64_t frame{};

    crossfade_frames() {
        packet.view.internal_width = 32;
        packet.view.internal_height = 32;
    }

    void prepare() {
        ++frame;
        prepare_another_view();
    }

    void prepare_another_view() {
        packet.view.frame_index = frame;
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
        packet.required.bits |= feature_bit(KHAOZ_RENDER_FEATURE_LIT_VISIBILITY);
        CHECK(packet.refusal() == KHAOZ_RENDER_FEATURE_LIT_VISIBILITY);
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
        packet.required.bits |= feature_bit(KHAOZ_RENDER_FEATURE_RESERVED_1);
        CHECK(packet.refusal() == KHAOZ_RENDER_FEATURE_RESERVED_1);
        packet.required.bits = feature_bit(KHAOZ_RENDER_FEATURE_PARTICLES);
        CHECK(packet.refusal() == KHAOZ_RENDER_FEATURE_PARTICLES);
        packet.required.bits = 0;
        packet.transition.style = 2;
        CHECK(packet.refusal() == KHAOZ_RENDER_FEATURE_TRANSITION);
    }

    TEST_CASE("APreparedTargetChangeEndsTheCrossfadeHistoryWithoutARecord") {
        for (const auto& input : key_inputs) {
            const std::string name{input.name};
            CAPTURE(name);
            crossfade_frames edge;
            edge.record();
            const auto recorded = edge.packet;
            input.change(edge.packet);
            edge.prepare();
            edge.packet = recorded;
            edge.begin_crossfade();
            edge.record();
            CHECK_FALSE(edge.draws_the_origin());
            CHECK(edge.draws_the_fallback());
            edge.begin_crossfade();
            edge.prepare();
            CHECK(edge.draws_the_origin());

            crossfade_frames held;
            held.record();
            held.begin_crossfade();
            held.record();
            held.prepare();
            CHECK(held.draws_the_origin());
            const auto captured = held.packet;
            input.change(held.packet);
            held.prepare();
            held.packet = captured;
            held.prepare();
            CHECK(held.draws_the_origin() != input.ends_snapshot);
            CHECK(held.draws_the_fallback() == input.ends_snapshot);
        }
    }

    TEST_CASE("TheCrossfadeSourceFollowsTheInternalBloomManagedAllocates") {
        for (const auto& change : bloom_changes) {
            const std::string name{change.name};
            CAPTURE(name);
            crossfade_frames edge;
            const auto configure = [&](const bloom_frame& frame) {
                edge.packet.quality.flags = KHAOZ_RENDER_QUALITY_MOTION;
                if (frame.resolves)
                    edge.packet.quality.flags |= KHAOZ_RENDER_QUALITY_TEMPORAL_RESOLVE;
                edge.packet.post.flags = frame.bloom ? uint32_t{KHAOZ_RENDER_POST_BLOOM} : 0U;
                edge.packet.resolve.internal_bloom = frame.internal_bloom ? 1U : 0U;
            };
            configure(change.before);
            edge.record();
            configure(change.after);
            edge.begin_crossfade();
            edge.record();
            CHECK(edge.draws_the_origin() == change.keeps_color);
            CHECK(edge.draws_the_fallback() != change.keeps_color);
        }
    }

    TEST_CASE("ALaterViewOfAFrameChangesTheCrossfadeHistoryOnlyWhenItRecords") {
        for (const auto& input : key_inputs) {
            const std::string name{input.name};
            CAPTURE(name);
            for (const bool recorded : {false, true}) {
                CAPTURE(recorded);
                crossfade_frames edge;
                edge.record();
                const auto first = edge.packet;
                input.change(edge.packet);
                edge.prepare_another_view();
                if (recorded)
                    edge.storage.note_recorded();
                edge.packet = first;
                edge.begin_crossfade();
                edge.prepare();
                CHECK(edge.draws_the_origin() != recorded);
                CHECK(edge.draws_the_fallback() == recorded);
            }

            crossfade_frames held;
            held.record();
            held.begin_crossfade();
            held.record();
            const auto captured = held.packet;
            input.change(held.packet);
            held.prepare_another_view();
            held.packet = captured;
            held.prepare();
            CHECK(held.draws_the_origin());
        }
    }
}

} // namespace khaoz::render
