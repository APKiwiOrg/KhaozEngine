#include "gpu_wait_control.hpp"

#include <future>

namespace {
using namespace khaoz::gpu::test;
using khaoz::gpu::abi_u32;

khaoz_gpu_device_counters counters(const headless& device) {
    khaoz_gpu_device_counters result{};
    result.size = sizeof(result);
    result.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    ok(khaoz_gpu_device_read_counters(device.id, &result, nullptr));
    CHECK(result.frames_begun == 0);
    CHECK(result.acquire_wait_count == 0);
    CHECK(result.acquire_wait_ns == 0);
    return result;
}

void submit(const headless& device, khaoz_gpu_handle uniform = 0) {
    const auto commands = device.recording();
    const uint32_t value = 1;
    if (uniform != 0)
        ok(khaoz_gpu_commands_update_buffer(device.id, commands, uniform, 0, &value, sizeof(value), nullptr));
    ok(khaoz_gpu_commands_end(device.id, commands, nullptr));
    ok(khaoz_gpu_submit(device.id, commands, nullptr, 0, nullptr));
}

void drain(const headless& device) {
    uint32_t completed{};
    ok(khaoz_gpu_device_wait(device.id, forever, &completed, nullptr));
    REQUIRE(completed == 1);
}

void boundary(const headless& device) { ok(khaoz_gpu_device_frame_boundary(device.id, nullptr)); }
} // namespace

TEST_SUITE("GpuWait") {
    TEST_CASE("CountersCountOnlyDrainsThatWait") {
        const wait_control control;
        headless device;
        drain(device);
        CHECK(counters(device).drain_count == 0);
        submit(device);
        uint32_t complete{};
        ok(khaoz_gpu_device_wait(device.id, 0, &complete, nullptr));
        CHECK(complete == 0);
        CHECK(counters(device).drain_count == 0);
        drain(device);
        const auto waited = counters(device);
        CHECK(waited.drain_count == 1);
        CHECK(waited.drain_ns > 0);
        CHECK(waited.backpressure_stall_count == 0);
        CHECK(waited.backpressure_stall_ns == 0);
        CHECK(waited.off_timeline_deferred == 0);
        CHECK(waited.off_timeline_outstanding == 0);
        drain(device);
        const auto idle = counters(device);
        CHECK(idle.drain_count == waited.drain_count);
        CHECK(idle.drain_ns == waited.drain_ns);
        device.verify_and_close();
    }

    TEST_CASE("CountersCountOnlyBusyUniformRingBoundaries") {
        const wait_control control;
        headless device;
        const auto uniform = device.buffer(abi_u32(KHAOZ_GPU_BUFFER_UNIFORM));
        submit(device, uniform);
        boundary(device);
        boundary(device);
        CHECK(counters(device).backpressure_stall_count == 0);
        boundary(device);
        const auto stalled = counters(device);
        CHECK(stalled.backpressure_stall_count == 1);
        CHECK(stalled.backpressure_stall_ns > 0);
        CHECK(stalled.drain_count == 0);
        CHECK(stalled.drain_ns == 0);
        CHECK(stalled.off_timeline_deferred == 0);
        CHECK(stalled.off_timeline_outstanding == 0);
        submit(device);
        boundary(device);
        boundary(device);
        boundary(device);
        CHECK(counters(device).backpressure_stall_count == stalled.backpressure_stall_count);
        CHECK(counters(device).backpressure_stall_ns == stalled.backpressure_stall_ns);
        device.verify_and_close();
    }

    TEST_CASE("CountersTrackOnlyDeferredDeviceUniformWritesUntilRetirement") {
        const wait_control control;
        headless device;
        const auto uniform = device.buffer(abi_u32(KHAOZ_GPU_BUFFER_UNIFORM));
        const auto vertex = device.buffer(abi_u32(KHAOZ_GPU_BUFFER_VERTEX));
        const uint32_t value = 2;
        const auto update = [&](khaoz_gpu_handle target) {
            ok(khaoz_gpu_buffer_update(device.id, target, 0, &value, sizeof(value), nullptr));
        };
        update(uniform);
        CHECK(counters(device).off_timeline_deferred == 0);
        submit(device, uniform);
        boundary(device);
        update(vertex);
        CHECK(counters(device).off_timeline_deferred == 0);
        update(uniform);
        const auto deferred = counters(device);
        CHECK(deferred.off_timeline_deferred == 1);
        CHECK(deferred.off_timeline_outstanding == 1);
        CHECK(deferred.backpressure_stall_count == 0);
        CHECK(deferred.drain_count == 0);
        drain(device);
        const auto retired = counters(device);
        CHECK(retired.off_timeline_deferred == deferred.off_timeline_deferred);
        CHECK(retired.off_timeline_outstanding == 0);
        device.verify_and_close();
    }

    TEST_CASE("CountersAreReadableWhileTheDriverParksASubmission") {
        const wait_control control;
        headless device;
        const auto commands = device.recording();
        ok(khaoz_gpu_commands_end(device.id, commands, nullptr));
        control.invoke(gpu_fixture_command::hold_submit);
        auto pending =
            std::async(std::launch::async, [&] { return khaoz_gpu_submit(device.id, commands, nullptr, 0, nullptr); });
        control.invoke(gpu_fixture_command::await_submit);
        khaoz_gpu_device_counters sampled{};
        sampled.size = sizeof(sampled);
        sampled.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
        const auto status = khaoz_gpu_device_read_counters(device.id, &sampled, nullptr);
        control.invoke(gpu_fixture_command::release_submit);
        ok(pending.get());
        ok(status);
        CHECK(sampled.drain_count == 0);
        CHECK(sampled.backpressure_stall_count == 0);
        CHECK(sampled.off_timeline_deferred == 0);
        drain(device);
        device.verify_and_close();
    }
}
