#include "gpu_draw_shader_fixture.hpp"
#include "gpu_uniform_copy_shader_fixture.hpp"
#include "gpu_uniform_scene.hpp"
#include "gpu_wait_control.hpp"

namespace {
using namespace khaoz::gpu::test;

struct vulkan_scene {
    wait_control control;
    headless device{sync_request()};
    uniform_scene scene{device.id, shaders()};

    static khaoz_gpu_device_desc sync_request() {
        auto request = headless_request();
        request.validation = KHAOZ_GPU_VALIDATION_SYNC;
        return request;
    }

    static uniform_shaders shaders() {
        const auto draws = std::as_bytes(std::span(draw_shader_words));
        const auto copies = std::as_bytes(std::span(uniform_copy_shader_words));
        return {KHAOZ_GPU_SHADER_PAYLOAD_SPIRV, {draws, "vert"}, {draws, "frag"}, {copies, "main"}};
    }
};
} // namespace

TEST_SUITE("GpuWait") {
    TEST_CASE("UniformWritesAheadOfTheirDrawsKeepOnePass") {
        vulkan_scene vulkan;
        check_writes_ahead_of_their_draws(vulkan.scene,
                                          [&](khaoz_gpu_handle) { return vulkan.control.begun_renderings(); });
        vulkan.device.verify_and_close();
    }

    TEST_CASE("UniformWriteBehindAUseStaysBehindIt") {
        vulkan_scene vulkan;
        check_writes_behind_a_use(vulkan.scene);
        vulkan.device.verify_and_close();
    }

    TEST_CASE("UniformWriteBehindAUseInANewFrameSegmentStaysBehindIt") {
        vulkan_scene vulkan;
        const auto& scene = vulkan.scene;
        const auto list = scene.begin();
        scene.draw_fixed(list, 0, 0);
        const auto other = scene.begin();
        scene.write(other, 0, white);
        scene.submit(other);
        // The submitted write moves the open list to the next segment.
        scene.write(list, 0, red);
        scene.draw_fixed(list, 1, 0);
        scene.write(list, 0, green);
        scene.draw_fixed(list, 2, 0);
        scene.submit(list);
        const auto seen = scene.painted();
        CHECK(seen[1] == red);
        CHECK(seen[2] == green);
        vulkan.device.verify_and_close();
    }

    TEST_CASE("UniformWriteStaysBehindAUseThatThousandsOfDrawsFollowed") {
        vulkan_scene vulkan;
        const auto& scene = vulkan.scene;
        const auto list = scene.begin();
        scene.write(list, 0, red);
        scene.draw(list, 0, 0);
        for (uint32_t draw = 0; draw < 5000; ++draw)
            scene.draw(list, 3, 1 + draw % 2);
        scene.write(list, 0, green);
        scene.draw(list, 1, 0);
        scene.submit(list);
        const auto seen = scene.painted();
        CHECK(seen[0] == red);
        CHECK(seen[1] == green);
        vulkan.device.verify_and_close();
    }

    TEST_CASE("OverlappingUniformWritesLandInTheirOrder") {
        vulkan_scene vulkan;
        check_overlapping_writes(vulkan.scene);
        vulkan.device.verify_and_close();
    }

    TEST_CASE("RecordedUniformWriteWinsOverDeviceWrites") {
        vulkan_scene vulkan;
        check_device_writes_around_a_list(vulkan.scene);
        vulkan.device.verify_and_close();
    }

    TEST_CASE("DroppedListLeavesItsUniformWritesOut") {
        vulkan_scene vulkan;
        check_dropped_list(vulkan.scene);
        vulkan.device.verify_and_close();
    }

    TEST_CASE("ListsRecordedTogetherKeepTheirOwnUniforms") {
        vulkan_scene vulkan;
        check_lists_recorded_together(vulkan.scene);
        vulkan.device.verify_and_close();
    }
}
