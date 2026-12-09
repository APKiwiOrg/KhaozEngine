#include "render/p1_recording_passes.hpp"
#include "render_assets_fixture.hpp"

namespace {

using namespace khaoz::render;
using namespace khaoz::render::test;

TEST_SUITE("RenderMaterialGenerations") {
    TEST_CASE("ResizeKeepsMaterialSetsAndSetZeroPublicationReplacesThem") {
        khaoz::gpu::test::headless device;
        {
            const assets_fixture scene(device.id);
            const auto reflection = rigid_reflection();
            register_rigid(scene.renderer, false, reflection);
            auto& renderer = resolve(scene.renderer);
            auto& assets = renderer.assets;
            const khaoz_assets_material_desc white{sizeof(white), KHAOZ_ASSETS_DESCRIPTOR_VERSION, 0, 0.0f};
            const auto material = assets.create_material(white);
            const auto mesh = assets.create_mesh(mesh_request(material));
            const auto initial = present(assets.mesh(mesh)).material_set.id();

            const khaoz_render_renderer_desc desc{sizeof(desc),
                                                  KHAOZ_RENDER_DESCRIPTOR_VERSION,
                                                  device.id,
                                                  KHAOZ_GPU_BACKEND_VULKAN,
                                                  1,
                                                  {KHAOZ_GPU_FORMAT_RGBA8_UNORM},
                                                  KHAOZ_RENDER_NO_DEPTH,
                                                  1};
            pass_list passes;
            auto upload = std::make_unique<p1_frame_upload>();
            auto opaque = std::make_unique<p1_opaque>(*upload);
            passes.push_back(std::move(upload));
            passes.push_back(std::move(opaque));
            frame_recording recording{desc, std::move(passes)};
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
}
} // namespace
