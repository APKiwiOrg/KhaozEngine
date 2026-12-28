#include "render/asset_checks.hpp"
#include "render/p1_recording_passes.hpp"
#include "render_assets_fixture.hpp"

namespace {

using namespace khaoz::render;
using namespace khaoz::render::test;

class late_frame_binding final : public recording_pass {
  public:
    late_frame_binding() : recording_pass(recording_slot::after_opaque) {}

    pass_access access(const pass_context&) const override { return {}; }
    void prepare(pass_context& context) override {
        auto& renderer = context.renderer;
        uniform_ = renderer.gpu.create_buffer(rigid_resources::frame_uniform_bytes, gfx::buffer_usage::uniform);
        constexpr std::array<float, 4> green{0, 1, 0, 1};
        renderer.gpu.upload_buffer(uniform_.borrow(), 0, std::as_bytes(std::span{green}));
        renderer.rigid.bindings().publish(rigid_binding_owner::frame, 0,
                                          {uniform_.borrow().id(), 0, rigid_resources::frame_uniform_bytes});
        color = context.targets.attachment(frame_target::color);
    }
    void record(record_context&) override {}
    void abandon() noexcept override { uniform_.abandon(); }

    gfx::texture_handle color;

  private:
    gfx::owned_handle<gfx::object_kind::buffer> uniform_;
};

khaoz_render_renderer_desc recording_description(khaoz_gpu_handle device) {
    return {sizeof(khaoz_render_renderer_desc),
            KHAOZ_RENDER_DESCRIPTOR_VERSION,
            device,
            KHAOZ_GPU_BACKEND_VULKAN,
            1,
            {KHAOZ_GPU_FORMAT_RGBA8_UNORM},
            KHAOZ_RENDER_NO_DEPTH,
            1,
            0,
            0};
}

pass_list opaque_recording() {
    pass_list passes;
    auto upload = std::make_unique<p1_frame_upload>();
    auto opaque = std::make_unique<p1_opaque>(*upload);
    passes.push_back(std::move(upload));
    passes.push_back(std::move(opaque));
    return passes;
}

TEST_SUITE("RenderMaterialGenerations") {
    TEST_CASE("ResizeKeepsMaterialSetsAndSetZeroPublicationReplacesThem") {
        khaoz::gpu::test::headless device;
        {
            const assets_fixture scene(device.id);
            const auto reflection = rigid_reflection();
            register_rigid(scene.renderer, false, reflection);
            auto& renderer = resolve(scene.renderer);
            auto& assets = renderer.assets;
            const auto white = material_request();
            const auto material = assets.create_material(white);
            const auto mesh = assets.create_mesh(mesh_request(material));
            const auto initial = present(assets.mesh(mesh)).material_set.id();

            frame_recording recording{recording_description(device.id), opaque_recording(), {}};
            const auto list = renderer.gpu.create_commands();
            const gfx::recorder commands{renderer.gpu.borrow(), list.borrow()};
            const auto record = [&](int32_t width) {
                prepared_frame frame;
                frame.view.internal_width = width;
                frame.view.internal_height = 4;
                commands.begin();
                const auto result = recording.record(renderer, frame, list.borrow(), {});
                CHECK(result.recorded_pass_count == 1);
                commands.end();
                renderer.gpu.submit(list.borrow());
                REQUIRE(renderer.gpu.drain());
            };

            record(4);
            CHECK(present(assets.mesh(mesh)).material_set.id() == initial);
            record(8);
            CHECK(present(assets.mesh(mesh)).material_set.id() == initial);

            const auto replacement =
                renderer.gpu.create_buffer(rigid_resources::frame_uniform_bytes, gfx::buffer_usage::uniform);
            renderer.rigid.bindings().publish(rigid_binding_owner::frame, 0,
                                              {replacement.borrow().id(), 0, rigid_resources::frame_uniform_bytes});
            record(8);
            const auto rebuilt = present(assets.mesh(mesh)).material_set.id();
            CHECK(rebuilt != initial);
            record(8);
            CHECK(present(assets.mesh(mesh)).material_set.id() == rebuilt);
        }
        device.verify_and_close();
    }

    TEST_CASE("ASetZeroPublicationAfterOpaquePreparationReachesThatFramesDraw") {
        khaoz::gpu::test::headless device;
        {
            const assets_fixture scene(device.id);
            const auto reflection = rigid_reflection();
            register_rigid(scene.renderer, false, reflection);
            auto& renderer = resolve(scene.renderer);
            const auto white = material_request();
            const auto material = renderer.assets.create_material(white);
            renderer.assets.create_mesh(mesh_request(material));

            auto passes = opaque_recording();
            auto publish = std::make_unique<late_frame_binding>();
            const auto& reader = *publish;
            passes.push_back(std::move(publish));
            frame_recording recording{recording_description(device.id), std::move(passes), {}};
            const auto list = renderer.gpu.create_commands();
            const gfx::recorder commands{renderer.gpu.borrow(), list.borrow()};
            constexpr uint32_t width = 4;
            prepared_frame frame;
            frame.newest_asset = newest_asset();
            frame.post.flags = KHAOZ_RENDER_POST_HDR;
            frame.view.internal_width = width;
            frame.view.internal_height = width;
            frame.images.model[0] = 1;
            frame.images.model[3] = 1;
            frame.images.rigid.images.resize(1);
            frame.images.rigid.main_pass.push_back(1);
            frame.images.rigid.runs.push_back({.mesh_key = first_mesh_key, .count = 1});
            frame.results.rigid_instance_count = 1;

            commands.begin();
            const auto result = recording.record(renderer, frame, list.borrow(), {});
            REQUIRE(result.drawn_rigid_instance_count == 1);
            commands.end();
            renderer.gpu.submit(list.borrow());
            REQUIRE(renderer.gpu.drain());

            constexpr frame_target_key key{width, width, {}};
            const auto desc = frame_target_layout{key}.describe(frame_target::color);
            constexpr std::array<uint16_t, 4> green{0, 0x3c00, 0, 0x3c00};
            const auto pixels = read_texels(renderer.gpu, reader.color, desc, {0, sizeof(green)});
            constexpr auto offset = (width + 1) * sizeof(green);
            CHECK(
                std::ranges::equal(std::span{pixels}.subspan(offset, sizeof(green)), std::as_bytes(std::span{green})));
        }
        device.verify_and_close();
    }
}
} // namespace
