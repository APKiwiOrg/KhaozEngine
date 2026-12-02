#include "gpu_wait_control.hpp"

#include <future>

namespace {

using namespace khaoz::gpu::test;
using command = gpu_fixture_command;

struct upload_scene {
    wait_control control;
    headless device;
    khaoz_gpu_handle target = device.buffer(KHAOZ_GPU_BUFFER_VERTEX);

    khaoz_status update(khaoz_gpu_handle destination) const {
        const uint32_t value = 17;
        return khaoz_gpu_buffer_update(device.id, destination, 0, &value, sizeof(value), nullptr);
    }

    auto park_rejection(command rejection) {
        control.invoke(rejection);
        control.invoke(command::hold_submit);
        auto pending = std::async(std::launch::async, [this] {
            const auto status = update(target);
            control.invoke(command::update_returned);
            return status;
        });
        control.invoke(command::await_submit);
        return pending;
    }
};

} // namespace

TEST_SUITE("GpuWait") {
    TEST_CASE("RejectedUploadRetriesReleaseEachRecording") {
        upload_scene scene;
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
            CHECK_FALSE(after.staging_live);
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

    TEST_CASE("TeardownWaitsForRejectedUploadCleanup") {
        upload_scene scene;
        auto pending = scene.park_rejection(command::reject_device_oom);
        const auto revoked = khaoz_gpu_resource_destroy(scene.device.id, scene.target, nullptr);
        scene.control.invoke(command::hold_buffer_destroy);
        scene.control.invoke(command::release_submit);
        scene.control.invoke(command::await_cleanup_or_return);
        scene.control.invoke(command::hold_blocking_wait);
        auto close = std::async(std::launch::async, [&] { return khaoz_gpu_device_destroy(scene.device.id, nullptr); });
        scene.control.invoke(command::await_blocking_wait);
        const auto parked = scene.control.upload_state();
        scene.control.invoke(command::release_blocking_wait);
        scene.control.invoke(command::await_idle_return);
        scene.control.invoke(command::release_buffer_destroy);
        const auto rejected = pending.get();
        ok(close.get());
        scene.device.id = 0;
        ok(revoked);
        CHECK(rejected == KHAOZ_ERROR_OUT_OF_MEMORY);
        CHECK_FALSE(parked.pool_live);
        const auto after = scene.control.upload_state();
        CHECK(after.released_by_submitter);
        CHECK_FALSE(after.staging_live);
        CHECK_FALSE(after.target_live);
        CHECK(scene.device.validation_errors.load() == 0);
    }
}
