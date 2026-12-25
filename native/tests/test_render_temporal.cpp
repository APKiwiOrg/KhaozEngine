#include "gpu_shader_fixture.hpp"
#include "render/ambient_occlusion_pass.hpp"
#include "render/frame_packet.hpp"
#include "render/gfx/readback.hpp"
#include "render/ground_decal_pass.hpp"
#include "render/p1_recording_passes.hpp"
#include "render/post_chain_targets.hpp"
#include "render/temporal_history.hpp"
#include "render/temporal_resolve_passes.hpp"
#include "render_assets_fixture.hpp"

#if defined(__unix__) || defined(__APPLE__)
#include "gpu_wait_control.hpp"
#endif

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <memory>
#include <span>
#include <stdexcept>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace khaoz::render {
namespace {

constexpr uint64_t feature(uint32_t id) { return UINT64_C(1) << (id - 1); }

struct motion_packet {
    khaoz_render_packet_header header{KHAOZ_RENDER_PACKET_VERSION, sizeof(header), sizeof(motion_packet), 6};
    std::array<khaoz_render_packet_block, 6> blocks{{
        {KHAOZ_RENDER_BLOCK_FRAME_VIEW, offsetof(motion_packet, view), sizeof(view), 1, sizeof(view), 0},
        {KHAOZ_RENDER_BLOCK_QUALITY_SETTINGS, offsetof(motion_packet, quality), sizeof(quality), 1, sizeof(quality), 0},
        {KHAOZ_RENDER_BLOCK_TEMPORAL_SETTINGS, offsetof(motion_packet, settings), sizeof(settings), 1, sizeof(settings),
         0},
        {KHAOZ_RENDER_BLOCK_REQUIRED_FEATURES, offsetof(motion_packet, required), sizeof(required), 1, sizeof(required),
         0},
        {KHAOZ_RENDER_BLOCK_TEMPORAL_RESOLVE_SETTINGS, offsetof(motion_packet, resolve), sizeof(resolve), 1,
         sizeof(resolve), 0},
        {KHAOZ_RENDER_BLOCK_DEBUG_SETTINGS, offsetof(motion_packet, debug), sizeof(debug), 1, sizeof(debug), 0},
    }};
    khaoz_render_frame_view view{};
    khaoz_render_quality_settings quality{};
    khaoz_render_temporal_settings settings{};
    khaoz_render_required_features required{};
    khaoz_render_temporal_resolve_settings resolve{};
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

    uint32_t refusal(uint32_t max_color_attachments = KHAOZ_GPU_MAX_COLOR_ATTACHMENTS) const {
        prepared_frame_storage frames;
        prepare(frames);
        return frames.current().first_unported_feature(max_color_attachments);
    }
};

} // namespace

TEST_SUITE("RenderPackers") {
    TEST_CASE("MotionNeedsSingleSampleOutputsAndAResolveForItsDebugViews") {
        motion_packet packet;
        CHECK(packet.refusal() == 0);
        packet.quality.flags |= KHAOZ_RENDER_QUALITY_MOTION_VISIBILITY;
        CHECK(packet.refusal() == 0);
        packet.required.bits = 0;
        packet.debug.mode = KHAOZ_RENDER_DEBUG_HISTORY;
        CHECK(packet.refusal() == KHAOZ_RENDER_FEATURE_DEBUG_VIEW);
        packet.debug.mode = KHAOZ_RENDER_DEBUG_MOTION_VECTORS;
        packet.quality.flags = 0;
        CHECK(packet.refusal() == KHAOZ_RENDER_FEATURE_DEBUG_VIEW);
        packet.quality.flags = KHAOZ_RENDER_QUALITY_MOTION;
        packet.quality.sample_count = 4;
        CHECK(packet.refusal() == KHAOZ_RENDER_FEATURE_TEMPORAL);
        packet.quality.sample_count = 1;
        packet.settings.aa_mode = 4;
        CHECK(packet.refusal() == KHAOZ_RENDER_FEATURE_TEMPORAL);
        packet.settings.aa_mode = 0;
        for (const auto id :
             {KHAOZ_RENDER_FEATURE_SKINNING, KHAOZ_RENDER_FEATURE_FOLIAGE, KHAOZ_RENDER_FEATURE_PARTICLES}) {
            packet.required.bits = feature(id);
            CHECK(packet.refusal() == id);
        }
        packet.required.bits = feature(KHAOZ_RENDER_FEATURE_TILE_GROUND) | feature(KHAOZ_RENDER_FEATURE_SPLAT) |
                               feature(KHAOZ_RENDER_FEATURE_TERRAIN);
        CHECK(packet.refusal() == 0);
        --packet.header.block_count;
        packet.required.bits = feature(KHAOZ_RENDER_FEATURE_DEBUG_VIEW);
        CHECK(packet.refusal() == KHAOZ_RENDER_FEATURE_DEBUG_VIEW);
        packet.required.bits = feature(KHAOZ_RENDER_FEATURE_TEMPORAL);
        packet.quality.flags = 0;
        CHECK(packet.refusal() == KHAOZ_RENDER_FEATURE_TEMPORAL);
    }

    TEST_CASE("AResolveNeedsAnEntryOneSampleAndItsAttachments") {
        const auto refusal = [](auto&& change, uint32_t max_color_attachments = 5) {
            motion_packet packet;
            packet.quality.flags |= KHAOZ_RENDER_QUALITY_TEMPORAL_RESOLVE;
            packet.settings.history_detail = KHAOZ_RENDER_HISTORY_DISPLAY;
            packet.resolve.entry = KHAOZ_RENDER_TEMPORAL_ENTRY_SPLIT;
            change(packet);
            return packet.refusal(max_color_attachments);
        };
        const auto fine = [](motion_packet& packet) { packet.settings.history_detail = KHAOZ_RENDER_HISTORY_FINE; };
        CHECK(refusal([](motion_packet&) {}) == 0);
        CHECK(refusal([](motion_packet&) {}, 4) == KHAOZ_RENDER_FEATURE_TEMPORAL);
        CHECK(refusal([](motion_packet& packet) { packet.resolve.entry = KHAOZ_RENDER_TEMPORAL_ENTRY_FUSED; }, 4) == 0);
        CHECK(refusal([](motion_packet& packet) { packet.quality.flags ^= KHAOZ_RENDER_QUALITY_TEMPORAL_RESOLVE; },
                      4) == 0);
        CHECK(refusal(fine, 6) == 0);
        CHECK(refusal(fine, 5) == KHAOZ_RENDER_FEATURE_TEMPORAL);
        CHECK(refusal([](motion_packet& packet) { packet.resolve.counts_requested = 1; }) == 0);
        const std::array<void (*)(motion_packet&), 4> unported{
            [](motion_packet& packet) { packet.settings.history_detail = KHAOZ_RENDER_HISTORY_FINE + 1; },
            [](motion_packet& packet) { packet.resolve.entry = KHAOZ_RENDER_TEMPORAL_ENTRY_NONE; },
            [](motion_packet& packet) { packet.resolve.entry = KHAOZ_RENDER_TEMPORAL_ENTRY_SPLIT + 1; },
            [](motion_packet& packet) { packet.quality.sample_count = 4; },
        };
        for (const auto change : unported)
            CHECK(refusal(change) == KHAOZ_RENDER_FEATURE_TEMPORAL);
        for (uint32_t mode = KHAOZ_RENDER_DEBUG_HISTORY; mode <= KHAOZ_RENDER_DEBUG_SHIMMER; ++mode)
            CHECK(refusal([mode](motion_packet& packet) { packet.debug.mode = mode; }) == 0);
        CHECK(refusal([](motion_packet& packet) { packet.debug.mode = KHAOZ_RENDER_DEBUG_SHIMMER + 1; }) ==
              KHAOZ_RENDER_FEATURE_DEBUG_VIEW);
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
    pass_access access(const pass_context&) const override { return {}; }
    void prepare(pass_context& context) override {
        if (!context.frame.temporal.primary.resolves)
            return;
        post_chain_targets chain{context};
        chain_image = chain.texture(frame_target::ping_a);
        chain_width = chain.width();
        const auto& slot = context.history->write();
        const auto& previous = context.history->read();
        CHECK(slot.color.borrow().id() != previous.color.borrow().id());
        CHECK(slot.confidence.borrow().id() != previous.confidence.borrow().id());
        CHECK(slot.depth.borrow().id() != previous.depth.borrow().id());
        CHECK(slot.visibility.borrow().id() != previous.visibility.borrow().id());
        read = previous.color.borrow();
        write = slot.color.borrow();
        if (context.frame.temporal.resolve())
            visibility = context.history->visibility();
    }
    void record(pass_context& context) override {
        if (context.frame.temporal.resolve())
            context.history->store_visibility(lit, jitter);
        if (refuse)
            throw std::runtime_error("Refused after preparing the history targets");
        if (!context.frame.temporal.resolve())
            return;
        context.commands.set_framebuffer(context.history->write().resolve.borrow());
        context.commands.clear_color(0, {1, 0, 0, 1});
        context.commands.clear_color(1, {0, 1, 0, 1});
        context.commands.set_framebuffer(context.history->write().depth_store.borrow());
        context.commands.clear_color(0, {1, 0, 0, 1});
    }
    void abandon() noexcept override {}
    bool refuse{};
    bool lit{};
    std::array<float, 2> jitter{};
    visibility_read visibility;
    gfx::texture_handle read;
    gfx::texture_handle write;
    gfx::texture_handle chain_image;
    uint32_t chain_width{};
};

struct packet_recorder {
    test::assets_fixture scene;
    renderer_state& renderer;
    gfx::owned_handle<gfx::object_kind::commands> list;
    prepared_frame_storage frames;
    frame_packet packet;

    explicit packet_recorder(khaoz_gpu_handle device)
        : scene(device), renderer(test::resolve(scene.renderer)), list(renderer.gpu.create_commands()) {
        packet.view.internal_width = 16;
        packet.view.internal_height = 12;
        packet.view.display_width = 32;
        packet.view.display_height = 24;
        packet.view.view_projection[0] = 1.0F;
        packet.temporal.active_at_begin = 1;
        packet.quality.flags = KHAOZ_RENDER_QUALITY_MOTION;
    }

    void run(pass_list passes, recording_calls calls = {}) const {
        khaoz_render_renderer_desc desc{};
        desc.host_color_count = 1;
        desc.host_color_formats[0] = KHAOZ_GPU_FORMAT_RGBA8_UNORM;
        desc.host_depth_format = KHAOZ_RENDER_NO_DEPTH;
        desc.host_sample_count = 1;
        renderer.recording = frame_recording{desc, std::move(passes), recorded_diagnostics_readers, calls};
    }

    template <class Diagnostic> Diagnostic diagnostics(uint32_t kind) const {
        Diagnostic result{};
        uint32_t written{};
        khaoz_render_refusal failure{};
        REQUIRE(renderer.recording.copy_diagnostics({&result, sizeof(result), kind, written}, failure) == KHAOZ_OK);
        REQUIRE(written == sizeof(result));
        return result;
    }

    khaoz_render_temporal_diagnostics record(bool refuse = false) {
        frames.prepare(packet, KHAOZ_GPU_BACKEND_VULKAN);
        return record_prepared(refuse);
    }

    khaoz_render_temporal_diagnostics record_prepared(bool refuse = false) {
        const auto gpu = renderer.gpu;
        const gfx::recorder commands{gpu.borrow(), list.borrow()};
        auto& recording = renderer.recording;
        commands.begin();
        if (refuse) {
            CHECK_THROWS_AS(recording.record(renderer, frames.current(), list.borrow(), {}), std::runtime_error);
        } else {
            recording.record(renderer, frames.current(), list.borrow(), {});
            frames.note_recorded(recording.recorded_temporal(), recording.ambient_occlusion_refused());
        }
        commands.end();
        gpu.submit(list.borrow());
        REQUIRE(gpu.drain());
        return diagnostics<khaoz_render_temporal_diagnostics>(KHAOZ_RENDER_DIAGNOSTIC_TEMPORAL);
    }
};

struct temporal_recorder : packet_recorder {
    p1_frame_upload* upload{};
    history_user* probe{};

    explicit temporal_recorder(khaoz_gpu_handle device) : packet_recorder(device) {
        pass_list passes;
        auto buffers = std::make_unique<p1_frame_upload>();
        upload = buffers.get();
        passes.push_back(std::move(buffers));
        auto observer = std::make_unique<history_user>();
        probe = observer.get();
        passes.push_back(std::move(observer));
        run(std::move(passes));
    }

    khaoz_render_temporal_diagnostics record() { return packet_recorder::record(probe->refuse); }
};

// Clears the scene targets the resolve reads and keeps the mask it stored.
class resolved_scene final : public recording_pass {
  public:
    resolved_scene() : recording_pass(recording_slot::opaque) {}
    pass_access access(const pass_context&) const override {
        static constexpr std::array<recording_target, 3> writes{images[0], images[1], images[2]};
        return {.writes = writes};
    }
    void prepare(pass_context& context) override {
        stored = context.history->write().visibility.borrow();
        for (std::size_t i = 0; i < images.size(); ++i)
            targets_[i] = context.targets.framebuffer(std::array{context.targets.texture(images[i])});
    }
    void record(pass_context& context) override {
        for (const auto target : targets_) {
            context.commands.set_framebuffer(target);
            context.commands.clear_color(0, {});
        }
    }
    void abandon() noexcept override {}
    gfx::texture_handle stored;

  private:
    static constexpr std::array images{frame_target::color, frame_target::depth_color, frame_target::motion};
    std::array<gfx::framebuffer_handle, images.size()> targets_;
};

void register_resolve_programs(khaoz_renderer_token renderer) {
    constexpr auto image = static_cast<uint32_t>(KHAOZ_GPU_RESOURCE_TEXTURE_READ_ONLY);
    constexpr auto sampler = static_cast<uint32_t>(KHAOZ_GPU_RESOURCE_SAMPLER);
    constexpr auto uniform = static_cast<uint32_t>(KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER);
    constexpr std::array checked{image, image,   image,   image, image, image,
                                 image, sampler, uniform, image, image, uniform};
    constexpr std::array store{image, image, sampler, uniform};
    const auto add = [renderer](std::string_view id, std::string_view variant, std::span<const uint32_t> kinds) {
        std::vector<khaoz_gpu_shader_binding_v2> bindings;
        std::array<uint32_t, 3> slots{};
        for (const auto kind : kinds)
            bindings.push_back(test::reflected_binding(static_cast<uint32_t>(bindings.size()), kind,
                                                       KHAOZ_GPU_SHADER_FRAGMENT, slots));
        test::program_fixture program;
        for (auto* stage : {&program.vertex, &program.fragment}) {
            stage->bytes = shader_fixture_words.data();
            stage->byte_count = shader_fixture_bytes;
        }
        program.record.key = {id.data(), variant.data(), static_cast<uint32_t>(id.size()),
                              static_cast<uint32_t>(variant.size())};
        program.record.bindings = bindings.data();
        program.record.binding_count = static_cast<uint32_t>(bindings.size());
        const auto request = test::table(std::span{&program.record, 1});
        test::ok(khaoz_render_programs_register(renderer, &request, nullptr, 0, nullptr));
    };
    add("temporal.resolve", "checked", checked);
    add("temporal.resolve", "certified", std::span{checked}.first(9));
    add("temporal.depth-store", {}, store);
}

// Registers neither the occlusion nor the Fine programs, so a request for either meets a refusal.
struct resolve_recorder : packet_recorder {
    const resolved_scene* targets{};

    explicit resolve_recorder(khaoz_gpu_handle device) : packet_recorder(device) {
        register_resolve_programs(scene.renderer);
        auto cleared = std::make_unique<resolved_scene>();
        targets = cleared.get();
        auto uniforms = std::make_unique<temporal_uniform_upload>();
        auto resolve = std::make_unique<temporal_resolve_pass>(*uniforms, nullptr);
        auto decals = std::make_unique<ground_decal_upload>();
        auto occlusion = std::make_unique<ambient_occlusion_pass>(*decals);
        const recording_calls calls{.ambient_occlusion = occlusion.get(), .temporal_resolve = resolve.get()};
        pass_list passes;
        passes.push_back(std::move(uniforms));
        passes.push_back(std::move(decals));
        passes.push_back(std::move(cleared));
        passes.push_back(std::move(occlusion));
        passes.push_back(std::make_unique<temporal_opaque_copy>());
        passes.push_back(std::move(resolve));
        run(std::move(passes), calls);

        packet.quality.flags |= KHAOZ_RENDER_QUALITY_TEMPORAL_RESOLVE;
        packet.temporal.history_detail = KHAOZ_RENDER_HISTORY_DISPLAY;
        packet.temporal_resolve.entry = KHAOZ_RENDER_TEMPORAL_ENTRY_FUSED;
        for (const auto lane : {0, 5, 10, 15})
            packet.view.view[lane] = packet.view.projection[lane] = packet.view.view_projection[lane] = 1.0F;
    }

    khaoz_render_temporal_resolve_diagnostics resolved() const {
        return diagnostics<khaoz_render_temporal_resolve_diagnostics>(KHAOZ_RENDER_DIAGNOSTIC_TEMPORAL_RESOLVE);
    }
};

template <class Diagnostic> bool same_bytes(const Diagnostic& a, const Diagnostic& b) {
    return std::ranges::equal(std::as_bytes(std::span{&a, 1}), std::as_bytes(std::span{&b, 1}));
}

} // namespace

TEST_SUITE("RenderTargetPipelines") {
    TEST_CASE("OnlySuccessfulRecordsPublishHistoryPairsAndTargetGenerations") {
        khaoz::gpu::test::headless host;
        {
            temporal_recorder fixture{host.id};
            auto& packet = fixture.packet;
            auto& probe = *fixture.probe;
            packet.quality.flags |= KHAOZ_RENDER_QUALITY_TEMPORAL_RESOLVE;
            khaoz_render_rigid_instance row{};
            row.motion_key = 5;
            packet.rigid = std::as_bytes(std::span{&row, 1});
            packet.results.rigid_instance_count = 1;
            auto state = fixture.record();
            CHECK(state.allocated == 1);
            CHECK(state.read_index == 0);
            CHECK(state.write_index == 1);
            const auto first_write = probe.write;
            CHECK(fixture.record().write_index == 1);
            CHECK(probe.write.id() == first_write.id());
            const auto generation = state.generation;
            ++packet.view.frame_index;
            SUBCASE("A scene HDR switch resets the view and retains the fixed history formats") {
                packet.post.flags = KHAOZ_RENDER_POST_HDR;
                state = fixture.record();
                CHECK(state.history_valid == 0);
                CHECK(state.last_reset == KHAOZ_RENDER_RESET_DEVICE);
                CHECK(state.generation == generation);
                CHECK(state.read_index == 1);
                CHECK(state.write_index == 0);
                CHECK(probe.read.id() == first_write.id());
            }
            SUBCASE("Changing the detail grid replaces the pair") {
                packet.temporal.history_detail = 1;
                state = fixture.record();
                CHECK(state.last_reset == KHAOZ_RENDER_RESET_DETAIL);
                CHECK(state.generation == generation + 1);
                CHECK(state.read_index == 0);
                CHECK(probe.write.id() != first_write.id());
            }
            SUBCASE("Unrecorded views preserve the pair and previous camera") {
                state = fixture.record();
                CHECK(state.read_index == 1);
                CHECK(state.write_index == 0);
                CHECK(probe.read.id() == first_write.id());
                const auto prior = packet.view.frame_index;
                ++packet.view.frame_index;
                row.transform[12] = 1.0F;
                auto dropped = packet;
                dropped.view.view_projection[0] = 5.0F;
                SUBCASE("Dropped resize") {
                    --dropped.view.display_width;
                    fixture.frames.prepare(dropped, KHAOZ_GPU_BACKEND_VULKAN);
                }
                SUBCASE("Dropped resolve-off view") {
                    dropped.quality.flags = 0;
                    fixture.frames.prepare(dropped, KHAOZ_GPU_BACKEND_VULKAN);
                }
                SUBCASE("Refused replacement") {
                    ++packet.view.display_width;
                    probe.refuse = true;
                    CHECK(fixture.record().generation == generation);
                    CHECK(probe.read.id() != first_write.id());
                    probe.refuse = false;
                    --packet.view.display_width;
                }
                ++packet.view.frame_index;
                packet.view.render_origin[0] = 128.0F;
                packet.previous_rigid = dropped.rigid;
                state = fixture.record();
                CHECK(state.generation == generation);
                CHECK(state.history_valid == 1);
                CHECK(state.last_reset == KHAOZ_RENDER_RESET_FIRST_FRAME);
                CHECK(state.read_index == 0);
                CHECK(state.write_index == 1);
                CHECK(probe.write.id() == first_write.id());
                const auto& current = fixture.frames.current();
                const auto& previous = current.temporal.primary.previous;
                REQUIRE(previous.has_value());
                if (previous) {
                    CHECK(previous->frame_index == prior);
                    CHECK(previous->view_projection[12] == 128.0F);
                }
                REQUIRE(current.images.motion.transforms.size() == 1);
                CHECK(current.images.motion.transforms.front()[12] == -127.0F);
                ++packet.view.frame_index;
                packet.previous_rigid = {};
                ++packet.view.display_width;
                state = fixture.record();
                CHECK(state.generation == generation + 1);
                CHECK(state.read_index == 0);
                CHECK(state.last_reset == KHAOZ_RENDER_RESET_RESIZE);
                ++packet.view.frame_index;
                packet.quality.flags = KHAOZ_RENDER_QUALITY_MOTION;
                state = fixture.record();
                CHECK(state.allocated == 0);
                CHECK(state.resolve_index == -1);
                CHECK(state.generation == generation + 2);
            }
        }
        host.verify_and_close();
    }

    TEST_CASE("ACertificateServesTheNextRecordedFrameUntilHistoryOrItsImagesReset") {
        khaoz::gpu::test::headless host;
        {
            temporal_recorder fixture{host.id};
            auto& packet = fixture.packet;
            auto& probe = *fixture.probe;
            packet.quality.flags |= KHAOZ_RENDER_QUALITY_TEMPORAL_RESOLVE;
            const auto resolve = [&](bool lit, float jitter) {
                probe.lit = lit;
                probe.jitter = {jitter, -jitter};
                fixture.record();
                ++packet.view.frame_index;
                return probe.visibility;
            };
            CHECK_FALSE(resolve(true, 0.25F).ready);

            SUBCASE("A refused store changes neither the slot nor the jitter") {
                probe.refuse = true;
                resolve(false, 0.5F);
                probe.refuse = false;
            }
            SUBCASE("A later view of another size stores nothing") {
                --packet.view.frame_index;
                ++packet.view.display_width;
                ++packet.view.internal_width;
                fixture.record();
                --packet.view.display_width;
                --packet.view.internal_width;
                ++packet.view.frame_index;
            }
            const auto lit = resolve(false, 0.75F);
            CHECK(lit.ready);
            CHECK(lit.fully_lit);
            CHECK(lit.jitter == std::array{0.25F, -0.25F});
            const auto repeated = [&] {
                probe.lit = false;
                probe.jitter = {0.75F, -0.75F};
                fixture.record_prepared();
                return probe.visibility;
            }();
            CHECK(repeated.ready);
            CHECK(repeated.fully_lit);
            CHECK(repeated.jitter == lit.jitter);
            const auto shadowed = resolve(true, 0.125F);
            CHECK(shadowed.ready);
            CHECK_FALSE(shadowed.fully_lit);
            CHECK(shadowed.jitter == std::array{0.75F, -0.75F});

            packet.view.camera_cut = 1;
            const auto cut = resolve(true, 0.5F);
            packet.view.camera_cut = 0;
            CHECK_FALSE(cut.ready);
            CHECK_FALSE(cut.fully_lit);
            CHECK(cut.jitter == std::array{0.125F, -0.125F});
            CHECK(resolve(true, 0.5F).fully_lit);
            ++packet.view.display_width;
            const auto resized = resolve(true, 0.5F);
            CHECK_FALSE(resized.ready);
            CHECK(resized.jitter == std::array{0.0F, 0.0F});
        }
        host.verify_and_close();
    }

    TEST_CASE("ARecordThatReplacesTheHistoryResetsMotionAndEveryFollowingView") {
        khaoz::gpu::test::headless host;
        {
            temporal_recorder fixture{host.id};
            auto& packet = fixture.packet;
            std::array<khaoz_render_rigid_instance, 2> rows{};
            rows[0].motion_key = 5;
            packet.rigid = std::as_bytes(std::span{rows});
            packet.results.rigid_instance_count = static_cast<uint32_t>(rows.size());
            fixture.record();
            constexpr uint32_t frame_bytes = sizeof(motion_images::frame);
            constexpr uint32_t slot_bytes = sizeof(float) * 2;
            ++packet.view.frame_index;
            CHECK(fixture.record().motion_upload_bytes == frame_bytes + slot_bytes + 64);

            ++packet.view.frame_index;
            packet.quality.flags |= KHAOZ_RENDER_QUALITY_TEMPORAL_RESOLVE;
            const auto replaced = fixture.record();
            CHECK(replaced.history_valid == 0);
            CHECK(replaced.last_reset == KHAOZ_RENDER_RESET_RESIZE);
            CHECK(replaced.motion_upload_bytes == frame_bytes + slot_bytes);
            const auto& packed = fixture.frames.current().images.motion;
            CHECK(packed.reads_history());
            const auto uploaded = packed.without_history();
            CHECK_FALSE(uploaded.reads_history());
            CHECK(uploaded.slots == std::vector{-1.0F, -1.0F});
            CHECK(uploaded.frame[0] == 1.0F);
            CHECK(uploaded.frame[16] == 1.0F);

            const auto repeated = fixture.record_prepared();
            CHECK(repeated.history_valid == 0);
            CHECK(repeated.last_reset == KHAOZ_RENDER_RESET_RESIZE);
            CHECK(repeated.motion_upload_bytes == replaced.motion_upload_bytes);
            CHECK(repeated.write_index == replaced.write_index);
            CHECK(repeated.generation == replaced.generation);

            CHECK(fixture.record().history_valid == 0);
            CHECK_FALSE(fixture.frames.current().images.motion.reads_history());
            ++packet.view.frame_index;
            const auto next = fixture.record();
            CHECK(next.history_valid == 1);
            CHECK(next.last_reset == KHAOZ_RENDER_RESET_RESIZE);
        }
        host.verify_and_close();
    }

    TEST_CASE("DisplayImagesOutliveLaterViewsAndLeaveWithTheResolve") {
        khaoz::gpu::test::headless host;
        {
            temporal_recorder fixture{host.id};
            auto& packet = fixture.packet;
            auto& probe = *fixture.probe;
            packet.quality.flags |= KHAOZ_RENDER_QUALITY_TEMPORAL_RESOLVE;
            fixture.record();
            const auto recorded = probe.chain_image.id();
            CHECK(probe.chain_width == 32);

            packet.view.internal_width = 20;
            packet.view.display_width = 40;
            SUBCASE("A later view of another size works on its own scene targets") {
                fixture.record();
                CHECK(probe.chain_width == 20);
            }
            SUBCASE("A refused resolve of another size leaves them") {
                ++packet.view.frame_index;
                probe.refuse = true;
                fixture.record();
                probe.refuse = false;
                CHECK(probe.chain_width == 40);
            }
            CHECK(probe.chain_image.id() != recorded);
            packet.view.internal_width = 16;
            packet.view.display_width = 32;
            ++packet.view.frame_index;
            fixture.record();
            CHECK(probe.chain_image.id() == recorded);

            ++packet.view.frame_index;
            packet.view.internal_width = 20;
            fixture.record();
            const auto replaced = probe.chain_image.id();
            CHECK(probe.chain_width == 32);
            CHECK(replaced != recorded);

            ++packet.view.frame_index;
            packet.quality.flags = KHAOZ_RENDER_QUALITY_MOTION;
            fixture.record();
            ++packet.view.frame_index;
            packet.quality.flags |= KHAOZ_RENDER_QUALITY_TEMPORAL_RESOLVE;
            fixture.record();
            CHECK(probe.chain_image.id() != replaced);
        }
        host.verify_and_close();
    }

    TEST_CASE("AResolveWithoutTheVisibilityAttachmentStoresAFullyLitMask") {
        khaoz::gpu::test::headless host;
        {
            resolve_recorder fixture{host.id};
            for (uint32_t frame = 0; frame < 3; ++frame) {
                CHECK(fixture.record().lit_visibility == 0);
                const auto state = fixture.resolved();
                const uint32_t follows = frame == 0 ? 0U : 1U;
                CHECK(state.visibility_fully_lit == 1);
                CHECK(state.visibility_ready == follows);
                CHECK(state.certified == follows);
                const auto mask =
                    gfx::read_r8(fixture.renderer.gpu, fixture.targets->stored,
                                 {16, 12, gfx::pixel_format::r8_unorm, gfx::texture_usage::render_target});
                REQUIRE(mask.size() == size_t{16} * 12);
                CHECK(std::ranges::all_of(mask, [](uint8_t texel) { return texel == 255; }));
                ++fixture.packet.view.frame_index;
            }
        }
        host.verify_and_close();
    }

    TEST_CASE("ARepeatedRecordKeepsTheHistoryOfItsRefusedRequests") {
        khaoz::gpu::test::headless host;
        {
            resolve_recorder fixture{host.id};
            auto& packet = fixture.packet;
            khaoz_render_rigid_instance row{};
            row.motion_key = 5;
            packet.rigid = std::as_bytes(std::span{&row, 1});
            packet.results.rigid_instance_count = 1;
            const auto compare_settings = [&](float strength) {
                packet.temporal.ao_radius = packet.temporal.ao_strength = strength;
            };
            // A refused frame compares zero settings, so its history is valid only if the last frame recorded those.
            // A refused Fine grid was a change of its own, whichever settings the frame before it recorded.
            constexpr std::array<std::array<bool, 2>, 4> cases{
                {{true, false}, {false, false}, {true, true}, {false, true}}};
            for (const auto& [previous_plain, requests_fine] : cases) {
                const bool plain = previous_plain;
                const bool fine = requests_fine;
                CAPTURE(plain);
                CAPTURE(fine);
                const bool valid = plain && !fine;
                compare_settings(plain ? 0.0F : 0.5F);
                for (int frame = 0; frame < 2; ++frame) {
                    fixture.record();
                    ++packet.view.frame_index;
                }
                compare_settings(0.5F);
                packet.ambient_occlusion.radius = packet.ambient_occlusion.strength = 0.5F;
                packet.temporal.history_detail = fine ? KHAOZ_RENDER_HISTORY_FINE : KHAOZ_RENDER_HISTORY_DISPLAY;
                const auto first = fixture.record();
                const auto first_resolve = fixture.resolved();
                const auto refusal = fixture.diagnostics<khaoz_render_ambient_occlusion_failure>(
                    KHAOZ_RENDER_DIAGNOSTIC_AMBIENT_OCCLUSION_FAILURE);
                CHECK(refusal.reason == KHAOZ_RENDER_REASON_PROGRAM_UNKNOWN);
                if (fine) {
                    const auto detail = fixture.diagnostics<khaoz_render_history_detail_failure>(
                        KHAOZ_RENDER_DIAGNOSTIC_HISTORY_DETAIL_FAILURE);
                    CHECK(detail.reason == KHAOZ_RENDER_REASON_PROGRAM_UNKNOWN);
                    CHECK(first.last_reset == KHAOZ_RENDER_RESET_DETAIL);
                }
                CHECK(first.history_detail == KHAOZ_RENDER_HISTORY_DISPLAY);
                CHECK((first.detail_fallback == KHAOZ_RENDER_HISTORY_FALLBACK_CREATION_FAILED) == fine);
                const uint32_t expected = valid ? 1U : 0U;
                CHECK(first.history_valid == expected);
                CHECK(first.motion_upload_bytes == sizeof(motion_images::frame) + sizeof(float) + (valid ? 64U : 0U));
                CHECK(first_resolve.history_readable == expected);
                CHECK(first_resolve.certified == expected);
                CHECK(fixture.frames.current().images.temporal_resolve.readable() == valid);

                CHECK(same_bytes(fixture.record_prepared(), first));
                CHECK(same_bytes(fixture.resolved(), first_resolve));
                CHECK_FALSE(fixture.frames.current().images.ambient_occlusion.requested);

                packet.ambient_occlusion = {};
                packet.temporal.history_detail = KHAOZ_RENDER_HISTORY_DISPLAY;
                compare_settings(0.0F);
                ++packet.view.frame_index;
                CHECK(fixture.record().history_valid == 1);
                ++packet.view.frame_index;
            }
        }
        host.verify_and_close();
    }

    TEST_CASE("MotionUploadBuffersRetireOnlyOnSuccessfulWithdrawal") {
        khaoz::gpu::test::headless host;
        {
            temporal_recorder fixture{host.id};
            auto& packet = fixture.packet;
            std::array<khaoz_render_rigid_instance, 65> rows{};
            for (auto& row : rows)
                row.motion_key = 5;
            packet.rigid = std::as_bytes(std::span{rows});
            packet.results.rigid_instance_count = static_cast<uint32_t>(rows.size());
            fixture.record();
            ++packet.view.frame_index;
            fixture.record();
            const auto& upload = *fixture.upload;
            const auto handles = [&] {
                const auto* motion = upload.motion();
                REQUIRE(motion != nullptr);
                return std::array{motion->frame.buffer().id(), motion->slots.storage.borrow().id(),
                                  motion->transforms.borrow().id()};
            };
            const auto live = handles();
            for (const auto handle : live)
                REQUIRE(handle != 0);
            REQUIRE(upload.motion()->capacity >= rows.size());
            ++packet.view.frame_index;
            packet.quality.flags = 0;
            fixture.probe->refuse = true;
            fixture.record();
            CHECK(handles() == live);
            fixture.probe->refuse = false;
            fixture.record();
            CHECK(upload.motion() == nullptr);
            ++packet.view.frame_index;
            packet.quality.flags = KHAOZ_RENDER_QUALITY_MOTION;
            fixture.record();
            const auto fresh = handles();
            for (std::size_t i = 0; i < fresh.size(); ++i) {
                CHECK(fresh[i] != 0);
                CHECK(fresh[i] != live[i]);
            }
        }
        host.verify_and_close();
    }
}

#if defined(__unix__) || defined(__APPLE__)
TEST_SUITE("RenderDeviceLimits") {
    TEST_CASE("ASplitEntryBeyondTheDeviceAttachmentsRefusesBeforeTheListIsTouched") {
        const khaoz::gpu::test::wait_control control;
        control.invoke(gpu_fixture_command::limit_color_attachments);
        khaoz::gpu::test::headless host;
        {
            const test::assets_fixture scene{host.id};
            motion_packet packet;
            packet.quality.flags |= KHAOZ_RENDER_QUALITY_TEMPORAL_RESOLVE;
            packet.settings.history_detail = KHAOZ_RENDER_HISTORY_DISPLAY;
            constexpr khaoz_gpu_handle no_list = 0;
            const auto refusal = [&](uint32_t entry) {
                packet.resolve.entry = entry;
                khaoz_render_prepare_results prepared{};
                test::ok(khaoz_render_prepare(scene.renderer, &packet, sizeof(packet), &prepared, nullptr));
                khaoz_render_record_results recorded{};
                khaoz_render_refusal details{};
                CHECK(khaoz_render_record(scene.renderer, no_list, 0, &recorded, &details) != KHAOZ_OK);
                return details;
            };
            const auto split = refusal(KHAOZ_RENDER_TEMPORAL_ENTRY_SPLIT);
            CHECK(split.reason == KHAOZ_RENDER_REASON_FEATURE_UNPORTED);
            CHECK(split.feature == KHAOZ_RENDER_FEATURE_TEMPORAL);
            // The fused entry fits four attachments, so its record gets as far as the missing list.
            CHECK(refusal(KHAOZ_RENDER_TEMPORAL_ENTRY_FUSED).reason == KHAOZ_RENDER_REASON_RECORD_GPU_FAILURE);
        }
        host.verify_and_close();
    }
}
#endif

} // namespace khaoz::render
