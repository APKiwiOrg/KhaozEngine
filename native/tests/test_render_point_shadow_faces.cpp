#include "render/gfx/recorder.hpp"
#include "render/point_shadow_faces.hpp"
#include "render_assets_fixture.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cstdint>
#include <span>

namespace khaoz::render {

TEST_SUITE("RenderPointFaceRing") {
    TEST_CASE("A replacement face ring writes its entire native buffer") {
        gpu::test::headless device;
        {
            const test::assets_fixture fixture{device.id};
            auto& gpu = test::resolve(fixture.renderer).gpu;
            const auto stages = gfx::shader_stage::vertex | gfx::shader_stage::fragment;
            const auto layout =
                gpu.create_layout(std::array{gfx::layout_element{gfx::resource_kind::uniform_buffer, stages, true}});
            const auto verify_upload = [&](point_shadow_face_ring& ring, uint32_t rows) {
                ring.ensure(rows);
                const auto bytes = std::as_bytes(ring.prepare());
                const uint32_t expected = rows * 6U * 256U;
                REQUIRE(bytes.size() == expected);
                const auto list = gpu.create_commands();
                const gfx::recorder commands{gpu.borrow(), list.borrow()};
                commands.begin();
                commands.update_buffer(ring.buffer(), 0, bytes);
                const uint32_t extra{};
                khaoz_gpu_refusal refusal{};
                CHECK(khaoz_gpu_commands_update_buffer(device.id, list.borrow().id(), ring.buffer().id(), expected,
                                                       &extra, sizeof(extra),
                                                       &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
                CHECK(refusal.reason == KHAOZ_GPU_REASON_RANGE);
                commands.end();
                gpu.submit(list.borrow());
                REQUIRE(gpu.drain());
            };
            point_shadow_face_ring original{gpu, layout.borrow(), 2};
            original.commit_layout();
            verify_upload(original, 2);
            point_shadow_face_ring replacement{gpu, layout.borrow(), 2};
            replacement.reserve_transient_rows(1);
            replacement.commit_layout();
            verify_upload(replacement, 1);
            REQUIRE(replacement.use_layout_capacity(4));
            verify_upload(replacement, 4);
        }
        device.verify_and_close();
    }
}

} // namespace khaoz::render
