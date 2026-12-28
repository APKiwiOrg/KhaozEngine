#include "render/directional_shadow_pass.hpp"
#include "render/foliage_pass.hpp"
#include "render/frame_recording.hpp"
#include "render/gfx/readback.hpp"
#include "render/gfx/recorder.hpp"
#include "render/ground_decal_pass.hpp"
#include "render/interior_cut_pass.hpp"
#include "render/p1_recording_passes.hpp"
#include "render/p4_output_passes.hpp"
#include "render/point_shadow_pass.hpp"
#include "render/water_column_copy.hpp"
#include "render/water_ocean_pass.hpp"
#include "render/water_pass.hpp"
#include "render_assets_fixture.hpp"

#include <algorithm>

namespace {

using namespace khaoz::render;
using namespace khaoz::render::test;

constexpr uint32_t diagnostic_kind = 101;
constexpr std::array diagnostic_payload{std::byte{0x12}, std::byte{0x34}};
constexpr std::array fixture_readers{
    recorded_diagnostic_reader{
        diagnostic_kind,
        [](const recorded_frame_diagnostics& diagnostics) noexcept { return diagnostics.upload(diagnostic_kind); }},
};

enum class fixture_frame : uint8_t { successful = 1, failing = 2, inactive = 3 };

constexpr std::string_view image_name = "fixture.color";
constexpr std::array<recording_target, 1> output{image_name};

struct fixture_image {
    gfx::texture_desc description{0, 0, gfx::pixel_format::rgba8_unorm, gfx::texture_usage::render_target};
    gfx::texture_handle texture{};
};

class fixture_pass final : public recording_pass {
  public:
    explicit fixture_pass(fixture_image& image)
        : recording_pass(recording_slot::after_opaque, timing_group::model), image_(image) {}

    pass_access access(const pass_context&) const override { return {.writes = output}; }

    void prepare(pass_context& context) override {
        const auto& viewport = context.targets.layout().key();
        image_.description = {.width = viewport.width / 2,
                              .height = viewport.height / 2,
                              .format = gfx::pixel_format::rgba8_unorm,
                              .usage = gfx::texture_usage::render_target};
        image_.texture = context.targets.pass_texture(image_name, image_.description);
        framebuffer_ = context.targets.framebuffer(std::array{image_.texture});
        if (uniform_.borrow().id() == 0)
            uniform_ = context.renderer.gpu.create_buffer(16, gfx::buffer_usage::uniform);
        const std::array colors{gfx::color_attachment{image_.description.format}};
        pipeline_ = &context.pipeline({"fixture", "variant"}, {.colors = colors});
        set_ = context.targets.resource_set("fixture.uniform", pipeline_->layout(0),
                                            std::array{gfx::resource_binding{uniform_.borrow().id(), 0, 16}});
    }

    void record(record_context& context) override {
        constexpr std::array<float, 4> red{1, 0, 0, 1};
        context.commands.update_buffer(uniform_.borrow(), 0, std::as_bytes(std::span{red}));
        context.commands.set_framebuffer(framebuffer_);
        pipeline_->bind(context.commands, std::array{gfx::graphics_set_binding{0, set_}});
        context.commands.draw(3);
        ++context.result.recorded_draw_count;
    }

    void abandon() noexcept override { uniform_.abandon(); }

  private:
    fixture_image& image_;
    gfx::owned_handle<gfx::object_kind::buffer> uniform_;
    gfx::framebuffer_handle framebuffer_;
    const frame_pipeline* pipeline_{};
    gfx::set_handle set_;
};

class after_fixture final : public recording_pass {
  public:
    explicit after_fixture(std::size_t& kept)
        : recording_pass(recording_slot::post_chain, timing_group::post), kept_(kept) {}

    pass_access access(const pass_context& context) const override {
        return {.reads = output,
                .active = context.frame.view.frame_index != static_cast<int64_t>(fixture_frame::inactive)};
    }
    void prepare(pass_context& context) override { REQUIRE(context.targets.texture(image_name).id() != 0); }

    void record(record_context& context) override {
        if (context.frame.view.frame_index == static_cast<int64_t>(fixture_frame::failing)) {
            constexpr std::array pending{std::byte{0x56}};
            context.diagnostics.keep_upload(diagnostic_kind, pending);
            context.commands.set_framebuffer({});
        }
        context.diagnostics.keep_upload(diagnostic_kind, diagnostic_payload);
        kept_ = context.diagnostics.kept_uploads();
    }
    void abandon() noexcept override {}

  private:
    std::size_t& kept_;
};

// Writes what the water reads, apart from the shadow atlas.
class water_input_fixture final : public recording_pass {
  public:
    water_input_fixture() : recording_pass(recording_slot::opaque) {}

    pass_access access(const pass_context&) const override {
        static constexpr std::array<recording_target, 4> targets{frame_target::color, frame_target::depth,
                                                                 frame_target::depth_color, water_column_color};
        return {.writes = targets};
    }
    void prepare(pass_context&) override {}
    void record(record_context&) override {}
    void abandon() noexcept override {}
};

struct view_packet {
    khaoz_render_packet_header header{KHAOZ_RENDER_PACKET_VERSION, sizeof(header), sizeof(view_packet), 2};
    std::array<khaoz_render_packet_block, 2> blocks{{
        {KHAOZ_RENDER_BLOCK_FRAME_VIEW, offsetof(view_packet, view), sizeof(khaoz_render_frame_view), 1,
         sizeof(khaoz_render_frame_view), 0},
        {KHAOZ_RENDER_BLOCK_POST_SETTINGS, offsetof(view_packet, post), sizeof(khaoz_render_post_settings), 1,
         sizeof(khaoz_render_post_settings), 0},
    }};
    khaoz_render_frame_view view{};
    khaoz_render_post_settings post{};
};

struct recording_fixture {
    assets_fixture scene;
    renderer_state& renderer;
    fixture_image image{};
    std::size_t kept_uploads{};
    gfx::owned_handle<gfx::object_kind::commands> list;

    explicit recording_fixture(khaoz_gpu_handle device, uint32_t flags = KHAOZ_RENDER_RENDERER_KEEPS_UPLOADS)
        : scene(device), renderer(resolve(scene.renderer)), list(renderer.gpu.create_commands()) {
        program_fixture program;
        const auto request = table(std::span{&program.record, 1});
        ok(khaoz_render_programs_register(scene.renderer, &request, nullptr, 0, nullptr));

        pass_list passes;
        passes.push_back(std::make_unique<after_fixture>(kept_uploads));
        passes.push_back(std::make_unique<fixture_pass>(image));
        const khaoz_render_renderer_desc desc{sizeof(desc),
                                              KHAOZ_RENDER_DESCRIPTOR_VERSION,
                                              device,
                                              KHAOZ_GPU_BACKEND_VULKAN,
                                              1,
                                              {KHAOZ_GPU_FORMAT_RGBA8_UNORM},
                                              KHAOZ_RENDER_NO_DEPTH,
                                              1,
                                              flags,
                                              0};
        renderer.recording = frame_recording{desc, std::move(passes), fixture_readers};
    }

    void begin(int32_t size, fixture_frame frame) const {
        view_packet packet;
        packet.view.internal_width = size;
        packet.view.internal_height = size;
        packet.view.display_width = size;
        packet.view.display_height = size;
        packet.view.frame_index = static_cast<int64_t>(frame);
        packet.post.flags = KHAOZ_RENDER_POST_HDR;
        khaoz_render_prepare_results prepared{};
        ok(khaoz_render_prepare(scene.renderer, &packet, sizeof(packet), &prepared, nullptr));
        gfx::recorder{renderer.gpu.borrow(), list.borrow()}.begin();
    }

    void submit() const {
        gfx::recorder{renderer.gpu.borrow(), list.borrow()}.end();
        renderer.gpu.submit(list.borrow());
        REQUIRE(renderer.gpu.drain());
    }
};

TEST_SUITE("RenderRecordingPass") {
    TEST_CASE("Each production pass belongs to a timing group") {
        khaoz_render_renderer_desc description{};
        description.host_color_count = 1;
        description.host_color_formats[0] = KHAOZ_GPU_FORMAT_RGBA8_UNORM;
        description.host_depth_format = KHAOZ_RENDER_NO_DEPTH;
        description.host_sample_count = 1;
        const frame_recording recording{description};
        CHECK(recording.all_passes_have_timing_groups());

        const ground_decal_upload decals;
        CHECK(p4_scene_resolve{scene_resolve_stage::blob_depth}.timing() == timing_group::model);
        CHECK(p4_scene_resolve{scene_resolve_stage::depth_normal}.timing() == timing_group::transparents);
        CHECK(p4_scene_resolve{scene_resolve_stage::color}.timing() == timing_group::transparents);
        CHECK((ground_decal_pass{decal_stage::blob_shadows, decals}.timing() == timing_group::model));
        CHECK((ground_decal_pass{decal_stage::ground_decals, decals}.timing() == timing_group::transparents));
    }

    TEST_CASE("Shadow sampling requires a preceding atlas publication") {
        khaoz::gpu::test::headless device;
        {
            recording_fixture fixture{device.id};
            p1_frame_upload upload;
            prepared_frame frame;
            frame.view.internal_width = 6;
            frame.view.internal_height = 6;
            frame.view.display_width = 6;
            frame.view.display_height = 6;
            const auto map_shadows = [&] {
                frame.shadow.effective_mode = KHAOZ_RENDER_SHADOW_MAP;
                frame.shadow.resolution = 256;
                frame.shadow.cascade_count = 1;
            };
            pass_list passes;
            const water_ocean_pass ocean;
            const skinned_upload posed;
            const interior_cut_pass interiors;
            const deformed_skin_upload deformed;
            const foliage_upload plants;
            auto slot = recording_slot::opaque;
            auto atlas = point_shadow_target.front();
            SUBCASE("Point only") {
                frame.images.point_lights.records.resize(1);
                passes.push_back(std::make_unique<p1_opaque>(upload));
            }
            SUBCASE("Combined") {
                frame.images.point_lights.records.resize(1);
                map_shadows();
                auto producer =
                    std::make_unique<directional_shadow_pass>(upload, skin_uploads{posed, deformed}, interiors, plants);
                const auto* directional = producer.get();
                passes.push_back(std::move(producer));
                passes.push_back(std::make_unique<p1_opaque>(upload, directional));
            }
            SUBCASE("Water column") {
                map_shadows();
                frame.images.water.queued = true;
                frame.images.water.column_planes = 1;
                passes.push_back(std::make_unique<water_input_fixture>());
                passes.push_back(std::make_unique<water_pass>(ocean));
                slot = recording_slot::after_opaque;
                atlas = directional_shadow_target.front();
            }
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
            frame_recording recording{desc, std::move(passes), {}};
            fixture.begin(6, fixture_frame::successful);
            try {
                recording.record(fixture.renderer, frame, fixture.list.borrow(), {});
                FAIL("The recording accepted an absent shadow writer");
            } catch (const recording_dependency_failure& failure) {
                CHECK(failure.slot == slot);
                CHECK(failure.target == atlas);
            }
            fixture.submit();
        }
        device.verify_and_close();
    }

    TEST_CASE("ASeparatePassRowDrawsToItsViewportSizedTargetInSlotOrder") {
        khaoz::gpu::test::headless device;
        {
            recording_fixture fixture{device.id};
            gfx::texture_handle previous;
            for (const auto size : {6, 10}) {
                fixture.begin(size, fixture_frame::successful);
                khaoz_render_record_results recorded{};
                ok(khaoz_render_record(fixture.scene.renderer, fixture.list.borrow().id(), 0, 0, &recorded, nullptr));
                CHECK(recorded.recorded_draw_count == 1);
                fixture.submit();
                const auto& [description, texture] = fixture.image;
                CHECK(description.width == static_cast<uint32_t>(size / 2));
                CHECK(description.height == static_cast<uint32_t>(size / 2));
                CHECK(texture.id() != previous.id());
                const auto pixels = gfx::read_rgba(fixture.renderer.gpu, texture, description);
                REQUIRE(pixels.size() == size_t{description.width} * description.height * 4);
                constexpr std::array<uint8_t, 4> red{255, 0, 0, 255};
                CHECK(std::ranges::equal(std::span{pixels}.subspan(4 * (size_t{description.width} + 1), 4), red));
                previous = texture;
            }
        }
        device.verify_and_close();
    }

    TEST_CASE("ARecordKeepsItsUploadsOnlyForARendererThatWasAskedTo") {
        khaoz::gpu::test::headless device;
        {
            uint32_t flags{};
            std::size_t kept{};
            SUBCASE("Asked") {
                flags = KHAOZ_RENDER_RENDERER_KEEPS_UPLOADS;
                kept = 1;
            }
            SUBCASE("Not asked") {}
            recording_fixture fixture{device.id, flags};
            fixture.begin(6, fixture_frame::successful);
            khaoz_render_record_results recorded{};
            ok(khaoz_render_record(fixture.scene.renderer, fixture.list.borrow().id(), 0, 0, &recorded, nullptr));
            fixture.submit();
            CHECK(fixture.kept_uploads == kept);
            uint32_t size = 9;
            ok(khaoz_render_copy_recorded_diagnostics(fixture.scene.renderer, nullptr, 0, &size, diagnostic_kind,
                                                      nullptr));
            CHECK(size == kept * diagnostic_payload.size());
        }
        device.verify_and_close();
    }

    TEST_CASE("AnInactiveProducerLeavesItsKindEmptyInTheNextSuccessfulRecord") {
        khaoz::gpu::test::headless device;
        {
            recording_fixture fixture{device.id};
            const auto renderer = fixture.scene.renderer;
            const auto list = fixture.list.borrow().id();
            const auto record_and_query = [&](fixture_frame frame) {
                fixture.begin(6, frame);
                khaoz_render_record_results recorded{};
                ok(khaoz_render_record(renderer, list, 0, KHAOZ_RENDER_RECORD_MEASURE_PASS_TIMINGS, &recorded,
                                       nullptr));
                fixture.submit();
                uint32_t size{};
                ok(khaoz_render_copy_recorded_diagnostics(renderer, nullptr, 0, &size, diagnostic_kind, nullptr));
                CHECK(recorded.pass_timings.shadow_depth_ns == 0);
                CHECK(recorded.pass_timings.transparents_ns == 0);
                if (frame == fixture_frame::inactive)
                    CHECK(recorded.pass_timings.post_ns == 0);
                return size;
            };

            REQUIRE(record_and_query(fixture_frame::successful) == diagnostic_payload.size());
            CHECK(record_and_query(fixture_frame::inactive) == 0);
        }
        device.verify_and_close();
    }

    TEST_CASE("AFailedRecordPreservesTheLastSuccessfulDiagnostics") {
        khaoz::gpu::test::headless device;
        {
            recording_fixture fixture{device.id};
            const auto renderer = fixture.scene.renderer;
            const auto list = fixture.list.borrow().id();
            fixture.begin(6, fixture_frame::successful);
            khaoz_render_record_results recorded{};
            ok(khaoz_render_record(renderer, list, 0, 0, &recorded, nullptr));
            fixture.submit();

            uint32_t size{};
            khaoz_render_refusal refusal{};
            constexpr uint32_t unknown = 102;
            CHECK(khaoz_render_copy_recorded_diagnostics(renderer, nullptr, 0, &size, unknown, &refusal) ==
                  KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(refusal.reason == KHAOZ_RENDER_REASON_RECORDED_DIAGNOSTICS_KIND);
            CHECK(refusal.descriptor_value == unknown);
            CHECK(size == 0);
            ok(khaoz_render_copy_recorded_diagnostics(renderer, nullptr, 0, &size, diagnostic_kind, nullptr));
            CHECK(size == diagnostic_payload.size());

            fixture.begin(6, fixture_frame::failing);
            REQUIRE(khaoz_render_record(renderer, list, 0, 0, &recorded, &refusal) == KHAOZ_ERROR_FAULTED);
            CHECK(refusal.reason == KHAOZ_RENDER_REASON_RECORD_GPU_FAILURE);

            std::array<std::byte, diagnostic_payload.size()> bytes{};
            ok(khaoz_render_copy_recorded_diagnostics(renderer, bytes.data(), static_cast<uint32_t>(bytes.size()),
                                                      &size, diagnostic_kind, nullptr));
            CHECK(size == diagnostic_payload.size());
            CHECK(std::ranges::equal(bytes, diagnostic_payload));
        }
        device.verify_and_close();
    }
}
} // namespace
