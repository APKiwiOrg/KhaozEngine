#include "gpu/vulkan/dispatch.hpp"
#include "gpu_wait_control.hpp"

#include <future>

namespace {
using namespace khaoz::gpu::test;
using khaoz::gpu::abi_u32;
using command = gpu_fixture_command;

khaoz_gpu_handle submit_timestamp(const headless& device) {
    const khaoz_gpu_timestamp_pool_desc desc{sizeof(desc), KHAOZ_GPU_DESCRIPTOR_VERSION, 1};
    khaoz_gpu_handle pool{};
    ok(khaoz_gpu_timestamp_pool_create(device.id, &desc, &pool, nullptr));
    const auto commands = device.recording();
    for (const auto op : {KHAOZ_GPU_TIMESTAMP_BEGIN, KHAOZ_GPU_TIMESTAMP_WRITE, KHAOZ_GPU_TIMESTAMP_END}) {
        const khaoz_gpu_timestamp_command_desc marker{sizeof(marker), KHAOZ_GPU_DESCRIPTOR_VERSION, pool, abi_u32(op),
                                                      op == KHAOZ_GPU_TIMESTAMP_BEGIN ? 1u : 0u};
        ok(khaoz_gpu_commands_timestamps(device.id, commands, &marker, nullptr));
    }
    ok(khaoz_gpu_commands_end(device.id, commands, nullptr));
    const auto fence = device.fence();
    ok(khaoz_gpu_submit(device.id, commands, &fence, 1, nullptr));
    return fence;
}
} // namespace

TEST_SUITE("GpuWait") {
    TEST_CASE("TimestampDrainDoesNotConsumeALaterSubmission") {
        const wait_control control;
        control.invoke(command::require_idle_for_timestamp_queries);
        headless device;
        const auto first_fence = submit_timestamp(device);
        const auto later = device.recording();
        ok(khaoz_gpu_commands_end(device.id, later, nullptr));
        const auto later_fence = device.fence();
        const auto owner = khaoz::vulkan::device_for(device.id);
        REQUIRE(owner->physical.moltenvk);

        const auto admission_available = [&] {
            const std::unique_lock gate(owner->submission_gate, std::try_to_lock);
            return gate.owns_lock();
        };
        control.complete_submitted_work();
        control.invoke(command::hold_completion_counter);
        control.invoke(command::hold_device_idle);
        uint32_t completed{};
        auto drain = std::async(std::launch::async,
                                [&] { return khaoz_gpu_device_wait(device.id, forever, &completed, nullptr); });
        control.invoke(command::await_fault_counter);
        const bool admission_open_during_probe = admission_available();
        control.invoke(command::release_fault_counter);
        control.invoke(command::await_device_idle);

        std::promise<bool> admission;
        auto peer = std::async(std::launch::async, [&] {
            const bool can_enter = admission_available();
            if (!can_enter)
                admission.set_value(false);
            const auto status = khaoz_gpu_submit(device.id, later, &later_fence, 1, nullptr);
            if (can_enter)
                admission.set_value(true);
            return status;
        });
        const bool admission_open_at_idle = admission.get_future().get();
        control.invoke(command::release_device_idle);
        ok(drain.get());
        ok(peer.get());
        CHECK_FALSE(admission_open_during_probe);
        CHECK_FALSE(admission_open_at_idle);
        CHECK(completed == 1);
        uint32_t first_signaled{};
        uint32_t later_signaled{};
        ok(khaoz_gpu_fence_signaled(device.id, first_fence, &first_signaled, nullptr));
        ok(khaoz_gpu_fence_signaled(device.id, later_fence, &later_signaled, nullptr));
        CHECK(first_signaled == 1);
        CHECK(later_signaled == 0);

        khaoz_gpu_device_counters counters{};
        counters.size = sizeof(counters);
        counters.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
        ok(khaoz_gpu_device_read_counters(device.id, &counters, nullptr));
        CHECK(counters.drain_count == 0);
        CHECK(counters.drain_ns == 0);
        device.verify_and_close();
    }
}
