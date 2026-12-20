#include "render/frame_packet.hpp"
#include "render/temporal_history.hpp"
#include "render_assets_fixture.hpp"

#include <memory>
#include <stdexcept>
#include <utility>

#include <array>
#include <cstddef>
#include <cstdint>

namespace khaoz::render {
namespace {

constexpr uint64_t feature(uint32_t id) { return UINT64_C(1) << (id - 1); }

struct motion_packet {
    khaoz_render_packet_header header{KHAOZ_RENDER_PACKET_VERSION, sizeof(header), sizeof(motion_packet), 5};
    std::array<khaoz_render_packet_block, 5> blocks{{
        {KHAOZ_RENDER_BLOCK_FRAME_VIEW, offsetof(motion_packet, view), sizeof(view), 1, sizeof(view), 0},
        {KHAOZ_RENDER_BLOCK_QUALITY_SETTINGS, offsetof(motion_packet, quality), sizeof(quality), 1, sizeof(quality), 0},
        {KHAOZ_RENDER_BLOCK_TEMPORAL_SETTINGS, offsetof(motion_packet, settings), sizeof(settings), 1, sizeof(settings),
         0},
        {KHAOZ_RENDER_BLOCK_REQUIRED_FEATURES, offsetof(motion_packet, required), sizeof(required), 1, sizeof(required),
         0},
        {KHAOZ_RENDER_BLOCK_DEBUG_SETTINGS, offsetof(motion_packet, debug), sizeof(debug), 1, sizeof(debug), 0},
    }};
    khaoz_render_frame_view view{};
    khaoz_render_quality_settings quality{};
    khaoz_render_temporal_settings settings{};
    khaoz_render_required_features required{};
    khaoz_render_debug_settings debug{};

    motion_packet() {
        view.display_width = view.internal_width = 32;
        view.display_height = view.internal_height = 24;
        quality.sample_count = 1;
        quality.flags = KHAOZ_RENDER_QUALITY_MOTION;
        settings.active_at_begin = 1;
        settings.display_over_internal = 1;
        required.bits = feature(KHAOZ_RENDER_FEATURE_TEMPORAL) | feature(KHAOZ_RENDER_FEATURE_DEBUG_VIEW);
        debug.mode = KHAOZ_RENDER_DEBUG_MOTION_VECTORS;
    }

    void prepare(prepared_frame_storage& frames) const {
        frame_packet packet;
        khaoz_render_refusal error{};
        REQUIRE(read_frame_packet(this, sizeof(motion_packet), packet, error));
        frames.prepare(packet, KHAOZ_GPU_BACKEND_VULKAN);
    }

    uint32_t refusal() const {
        prepared_frame_storage frames;
        prepare(frames);
        return frames.current().first_unported_feature();
    }
};

} // namespace

TEST_SUITE("RenderPackers") {
    TEST_CASE("MotionNeedsSingleSampleOutputsAndOnlyTheMotionDebugProducer") {
        motion_packet packet;
        CHECK(packet.refusal() == 0);
        packet.quality.flags |= KHAOZ_RENDER_QUALITY_MOTION_VISIBILITY;
        CHECK(packet.refusal() == 0);
        packet.required.bits = 0;
        packet.debug.mode = 2;
        CHECK(packet.refusal() == KHAOZ_RENDER_FEATURE_DEBUG_VIEW);
        packet.debug.mode = KHAOZ_RENDER_DEBUG_MOTION_VECTORS;
        packet.quality.flags = 0;
        CHECK(packet.refusal() == KHAOZ_RENDER_FEATURE_DEBUG_VIEW);
        packet.quality.flags = KHAOZ_RENDER_QUALITY_MOTION;
        packet.quality.sample_count = 4;
        CHECK(packet.refusal() == KHAOZ_RENDER_FEATURE_TEMPORAL);
        packet.quality.sample_count = 1;
        packet.quality.flags |= KHAOZ_RENDER_QUALITY_TEMPORAL_RESOLVE;
        CHECK(packet.refusal() == KHAOZ_RENDER_FEATURE_TEMPORAL);
        packet.quality.flags = KHAOZ_RENDER_QUALITY_MOTION;
        packet.settings.aa_mode = 4;
        CHECK(packet.refusal() == KHAOZ_RENDER_FEATURE_TEMPORAL);
        packet.settings.aa_mode = 0;
        for (const auto id : {KHAOZ_RENDER_FEATURE_SKINNING, KHAOZ_RENDER_FEATURE_FOLIAGE, KHAOZ_RENDER_FEATURE_TERRAIN,
                              KHAOZ_RENDER_FEATURE_PARTICLES}) {
            packet.required.bits = feature(id);
            CHECK(packet.refusal() == id);
        }
        --packet.header.block_count;
        packet.required.bits = feature(KHAOZ_RENDER_FEATURE_DEBUG_VIEW);
        CHECK(packet.refusal() == KHAOZ_RENDER_FEATURE_DEBUG_VIEW);
        packet.required.bits = feature(KHAOZ_RENDER_FEATURE_TEMPORAL);
        packet.quality.flags = 0;
        CHECK(packet.refusal() == KHAOZ_RENDER_FEATURE_TEMPORAL);
    }

    TEST_CASE("ThePrimaryTemporalViewOwnsTheSequenceAndCombinedResetPrecedence") {
        motion_packet packet;
        prepared_frame_storage frames;
        packet.view.frame_index = 17;
        packet.settings.display_over_internal = 1.5F;
        packet.quality.flags |= KHAOZ_RENDER_QUALITY_TEMPORAL_RESOLVE;
        packet.prepare(frames);
        const auto primary = frames.current().temporal.primary.diagnostics;
        CHECK(primary.phase_count == 18);
        CHECK(primary.phase == 17);
        CHECK(primary.jitter_x == -0.21875F);
        CHECK(primary.last_reset == KHAOZ_RENDER_RESET_FIRST_FRAME);
        frames.note_recorded();
        packet.settings.display_over_internal = 1;
        packet.view.display_width = 19;
        packet.view.internal_width = 17;
        packet.prepare(frames);
        CHECK(frames.current().view.jitter_pixels[0] == 0);
        CHECK(frames.current().view.jitter_pixels[1] == 0);
        const auto& repeat = frames.current().temporal.primary.diagnostics;
        CHECK(repeat.phase_count == primary.phase_count);
        CHECK(repeat.display_width == primary.display_width);
        CHECK(repeat.internal_width == primary.internal_width);
        CHECK_FALSE(frames.current().temporal.resolve());
        frames.note_recorded();
        packet.view.frame_index = 18;
        packet.view.camera_cut = 1;
        packet.settings.turn_cut = 1;
        packet.settings.ao_strength = 1;
        packet.settings.history_detail = 1;
        packet.settings.viewport_scale = 2;
        packet.settings.aa_mode = 1;
        const auto reason = [&] {
            packet.prepare(frames);
            return frames.current().temporal.primary.diagnostics.last_reset;
        };
        CHECK(reason() == KHAOZ_RENDER_RESET_ANTI_ALIASING);
        packet.settings.aa_mode = 0;
        CHECK(reason() == KHAOZ_RENDER_RESET_RENDER_SCALE);
        packet.settings.viewport_scale = 0;
        CHECK(reason() == KHAOZ_RENDER_RESET_RESIZE);
        packet.view.display_width = packet.view.internal_width = 32;
        CHECK(reason() == KHAOZ_RENDER_RESET_DETAIL);
        packet.settings.history_detail = 0;
        CHECK(reason() == KHAOZ_RENDER_RESET_AMBIENT_OCCLUSION);
        packet.settings.ao_strength = 0;
        CHECK(reason() == KHAOZ_RENDER_RESET_CUT_REQUESTED);
        packet.view.camera_cut = 0;
        CHECK(reason() == KHAOZ_RENDER_RESET_CUT_DETECTED);
    }
}

namespace {

class history_user final : public recording_pass {
  public:
    history_user() : recording_pass(recording_slot::after_opaque) {}
    pass_access access(const pass_context& context) const override {
        return {.active = context.frame.temporal.primary.resolves};
    }
    void prepare(pass_context& context) override {
        const auto& slot = context.history->write();
        const auto& previous = context.history->read();
        CHECK(slot.color.borrow().id() != previous.color.borrow().id());
        CHECK(slot.confidence.borrow().id() != previous.confidence.borrow().id());
        CHECK(slot.depth.borrow().id() != previous.depth.borrow().id());
        read = previous.color.borrow();
        write = slot.color.borrow();
    }
    void record(pass_context& context) override {
        if (refuse)
            throw std::runtime_error("Refused after preparing the history targets");
        context.commands.set_framebuffer(context.history->write().resolve.borrow());
        context.commands.clear_color(0, {1, 0, 0, 1});
        context.commands.clear_color(1, {0, 1, 0, 1});
        context.commands.set_framebuffer(context.history->write().depth_store.borrow());
        context.commands.clear_color(0, {1, 0, 0, 1});
    }
    void abandon() noexcept override {}
    bool refuse{};
    gfx::texture_handle read;
    gfx::texture_handle write;
};

} // namespace

TEST_SUITE("RenderTargetPipelines") {
    TEST_CASE("OnlySuccessfulRecordsPublishHistoryPairsAndTargetGenerations") {
        khaoz::gpu::test::headless host;
        {
            test::assets_fixture scene{host.id};
            auto& renderer = test::resolve(scene.renderer);
            const auto gpu = renderer.gpu;
            const auto list = gpu.create_commands();
            const gfx::recorder commands{gpu.borrow(), list.borrow()};
            pass_list passes;
            auto observer = std::make_unique<history_user>();
            auto& probe = *observer;
            passes.push_back(std::move(observer));
            khaoz_render_renderer_desc desc{};
            desc.host_color_count = 1;
            desc.host_color_formats[0] = KHAOZ_GPU_FORMAT_RGBA8_UNORM;
            desc.host_depth_format = KHAOZ_RENDER_NO_DEPTH;
            desc.host_sample_count = 1;
            frame_recording recording{desc, std::move(passes), recorded_diagnostics_readers};
            prepared_frame_storage frames;
            motion_packet packet;
            packet.quality.flags |= KHAOZ_RENDER_QUALITY_TEMPORAL_RESOLVE;
            packet.view.internal_width = 16;
            packet.view.internal_height = 12;
            const auto record = [&] {
                packet.prepare(frames);
                commands.begin();
                if (probe.refuse) {
                    CHECK_THROWS_AS(recording.record(renderer, frames.current(), list.borrow(), {}),
                                    std::runtime_error);
                } else {
                    recording.record(renderer, frames.current(), list.borrow(), {});
                    frames.note_recorded();
                }
                commands.end();
                gpu.submit(list.borrow());
                REQUIRE(gpu.drain());
                khaoz_render_temporal_diagnostics result{};
                uint32_t written{};
                khaoz_render_refusal failure{};
                REQUIRE(recording.copy_diagnostics({&result, sizeof(result), KHAOZ_RENDER_DIAGNOSTIC_TEMPORAL, written},
                                                   failure) == KHAOZ_OK);
                REQUIRE(written == sizeof(result));
                return result;
            };
            auto state = record();
            CHECK(state.allocated == 1);
            CHECK(state.read_index == 0);
            CHECK(state.write_index == 1);
            const auto first_write = probe.write;
            CHECK(record().write_index == 1);
            CHECK(probe.write.id() == first_write.id());
            ++packet.view.frame_index;
            state = record();
            CHECK(state.read_index == 1);
            CHECK(state.write_index == 0);
            CHECK(probe.read.id() == first_write.id());
            const auto generation = state.generation;
            ++packet.view.frame_index;
            ++packet.view.display_width;
            probe.refuse = true;
            CHECK(record().generation == generation);
            CHECK(probe.read.id() != first_write.id());
            probe.refuse = false;
            --packet.view.display_width;
            state = record();
            CHECK(state.generation == generation);
            CHECK(state.history_valid == 0);
            CHECK(state.last_reset == KHAOZ_RENDER_RESET_RESIZE);
            CHECK(probe.write.id() == first_write.id());
            ++packet.view.frame_index;
            ++packet.view.display_width;
            state = record();
            CHECK(state.generation == generation + 1);
            CHECK(state.read_index == 0);
            CHECK(state.last_reset == KHAOZ_RENDER_RESET_RESIZE);
            ++packet.view.frame_index;
            packet.quality.flags = KHAOZ_RENDER_QUALITY_MOTION;
            state = record();
            CHECK(state.allocated == 0);
            CHECK(state.resolve_index == -1);
            CHECK(state.generation == generation + 2);
        }
        host.verify_and_close();
    }
}

} // namespace khaoz::render
