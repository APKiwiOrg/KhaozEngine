#include "gpu_records.hpp"
#include "gpu_upload_scene.hpp"

using namespace khaoz::gpu::test;
using command = gpu_fixture_command;

TEST_SUITE("GpuWait") {
    TEST_CASE("RejectedUploadRetriesReleaseEachRecording") {
        upload_scene scene;
        const auto capacity = [&] {
            auto memory = record<khaoz_gpu_device_memory>();
            ok(khaoz_gpu_device_read_memory(scene.device.id, &memory, nullptr));
            return memory.staging_capacity_bytes;
        };
        const auto before = capacity();
        for (auto failure : {command::reject_host_oom, command::reject_device_oom}) {
            auto pending = scene.park_rejection(failure);
            const auto live = scene.control.upload_state();
            if (failure == command::reject_device_oom)
                CHECK(khaoz_gpu_resource_destroy(scene.device.id, scene.target, nullptr) == KHAOZ_OK);
            scene.control.invoke(command::release_submit);
            CHECK(pending.get() == KHAOZ_ERROR_OUT_OF_MEMORY);
            CHECK(live.pool_live);
            CHECK(live.staging_live);
            CHECK(live.target_live);
            const auto after = scene.control.upload_state();
            CHECK_FALSE(after.pool_live);
            // The upload block goes back to the device, so the second rejection takes it again.
            CHECK(after.staging_live);
            CHECK(capacity() - before == uint64_t{256} * 1024);
            CHECK(after.target_live == (failure == command::reject_host_oom));
        }
        scene.device.verify_and_close();
    }

    TEST_CASE("FiniteRetirementLeavesALaterRejectionToItsSubmitter") {
        upload_scene scene;
        const auto first = scene.device.buffer(KHAOZ_GPU_BUFFER_VERTEX);
        ok(scene.update(first));
        const auto second = scene.device.buffer(KHAOZ_GPU_BUFFER_VERTEX);
        scene.control.invoke(command::observe_upload);
        ok(scene.update(second));
        ok(khaoz_gpu_resource_destroy(scene.device.id, second, nullptr));
        CHECK(scene.control.upload_state().target_live);
        ok(khaoz_gpu_resource_destroy(scene.device.id, first, nullptr));
        scene.control.complete_submitted_work();
        scene.control.invoke(command::hold_buffer_destroy);
        uint32_t completed{};
        auto drain = std::async(std::launch::async,
                                [&] { return khaoz_gpu_device_wait(scene.device.id, 0, &completed, nullptr); });
        scene.control.invoke(command::await_buffer_destroy);
        const auto other_release = khaoz_gpu_device_frame_boundary(scene.device.id, nullptr);
        const auto second_live = scene.control.upload_state().target_live;
        scene.control.invoke(command::reject_device_oom);
        const auto rejected = scene.update(scene.target);
        scene.control.invoke(command::release_buffer_destroy);
        ok(drain.get());
        CHECK(completed == 1);
        ok(other_release);
        CHECK_FALSE(second_live);
        CHECK(rejected == KHAOZ_ERROR_OUT_OF_MEMORY);
        const auto released = scene.control.upload_state();
        CHECK_FALSE(released.pool_live);
        CHECK(released.released_by_submitter);
        scene.device.verify_and_close();
    }
}
