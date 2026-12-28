#include "gpu/vulkan/dispatch.hpp"
#include "gpu_mutex_observation.hpp"
#include "gpu_wait_control.hpp"

#include <string_view>

namespace {

using namespace khaoz::gpu::test;
using khaoz::gpu::abi_u32;

// The record of a call that the loss turned into nothing, and of one that refused because of it.
void check_loss(const khaoz_gpu_refusal& refusal, std::string_view first_call) {
    CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_DEVICE_LOST));
    CHECK(refusal.driver_result == VK_ERROR_DEVICE_LOST);
    REQUIRE(refusal.driver_call != nullptr);
    CHECK(std::string_view{refusal.driver_call} == first_call);
}

khaoz_gpu_device_loss read_loss(const headless& device) {
    khaoz_gpu_device_loss loss{};
    loss.size = sizeof(loss);
    loss.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    ok(khaoz_gpu_device_read_loss(device.id, &loss, nullptr));
    return loss;
}

void lose_at_submit(const wait_control& control, const headless& device) {
    const auto commands = device.recording();
    ok(khaoz_gpu_commands_end(device.id, commands, nullptr));
    control.invoke(gpu_fixture_command::lose_next_submit);
    khaoz_gpu_refusal refusal{};
    ok(khaoz_gpu_submit(device.id, commands, nullptr, 0, &refusal));
    check_loss(refusal, "vkQueueSubmit2");
}

// Every answer a caller can still ask for after a loss, whichever call met it.
void check_lost_device(headless& device, khaoz_gpu_handle staging, khaoz_gpu_handle fence,
                       std::string_view first_call) {
    khaoz_gpu_refusal refusal{};
    uint32_t signaled{};
    ok(khaoz_gpu_fence_signaled(device.id, fence, &signaled, &refusal));
    CHECK(signaled == 1);
    check_loss(refusal, first_call);

    auto& busy_gate = khaoz::vulkan::device_for(device.id)->submission_gate;
    for (const uint64_t timeout : {uint64_t{0}, forever}) {
        uint32_t completed{};
        khaoz_status status{};
        CHECK(khaoz::gpu::mutex_test_access::completes_with_gate_held(
            busy_gate, [&] { status = khaoz_gpu_device_wait(device.id, timeout, &completed, &refusal); }));
        ok(status);
        CHECK(completed == 1);
        check_loss(refusal, first_call);
    }
    ok(khaoz_gpu_device_frame_boundary(device.id, &refusal));
    check_loss(refusal, first_call);
    ok(khaoz_gpu_device_drain_for_close(device.id, forever, &refusal));
    check_loss(refusal, first_call);

    void* mapped = &refusal;
    CHECK(khaoz_gpu_buffer_map(device.id, staging, abi_u32(KHAOZ_GPU_MAP_READ), &mapped, &refusal) ==
          KHAOZ_ERROR_FAULTED);
    CHECK(mapped == nullptr);
    check_loss(refusal, first_call);
    uint32_t value = 23;
    uint32_t completed{};
    CHECK(khaoz_gpu_buffer_try_read(device.id, staging, fence, 0, &value, sizeof(value), &completed, &refusal) ==
          KHAOZ_ERROR_FAULTED);
    CHECK(value == 23);
    check_loss(refusal, first_call);
    const khaoz_gpu_timestamp_pool_desc timestamps{sizeof(timestamps), KHAOZ_GPU_DESCRIPTOR_VERSION, 1};
    khaoz_gpu_handle pool{};
    CHECK(khaoz_gpu_timestamp_pool_create(device.id, &timestamps, &pool, &refusal) == KHAOZ_ERROR_FAULTED);
    check_loss(refusal, first_call);

    ok(khaoz_gpu_buffer_update(device.id, staging, 0, &value, sizeof(value), &refusal));
    check_loss(refusal, first_call);
    const khaoz_gpu_buffer_desc wanted{sizeof(wanted), KHAOZ_GPU_DESCRIPTOR_VERSION, 64,
                                       abi_u32(KHAOZ_GPU_BUFFER_VERTEX)};
    khaoz_gpu_handle created{};
    CHECK(khaoz_gpu_buffer_create(device.id, &wanted, &created, &refusal) == KHAOZ_ERROR_FAULTED);
    CHECK(created == 0);
    check_loss(refusal, first_call);
    ok(khaoz_gpu_resource_destroy(device.id, device.fence(), nullptr));

    const auto loss = read_loss(device);
    CHECK(loss.lost == 1);
    CHECK(loss.driver_result == VK_ERROR_DEVICE_LOST);
    REQUIRE(loss.driver_call != nullptr);
    CHECK(std::string_view{loss.driver_call} == first_call);
    CHECK(device.validation_errors.load() == 0);
    ok(khaoz_gpu_device_destroy(std::exchange(device.id, 0), &refusal));
    check_loss(refusal, first_call);
}

} // namespace

TEST_SUITE("GpuWait") {
    TEST_CASE("LossAtSubmitTakesTheListAndArmsNoFence") {
        const wait_control control;
        headless device;
        const auto staging = device.buffer(KHAOZ_GPU_BUFFER_STAGING);
        const auto fence = device.fence();
        CHECK(read_loss(device).lost == 0);
        CHECK(read_loss(device).driver_call == nullptr);

        const auto commands = device.recording();
        const auto uniform = device.buffer(KHAOZ_GPU_BUFFER_UNIFORM);
        const uint32_t value = 7;
        ok(khaoz_gpu_commands_update_buffer(device.id, commands, uniform, 0, &value, sizeof(value), nullptr));
        ok(khaoz_gpu_commands_end(device.id, commands, nullptr));
        control.invoke(gpu_fixture_command::lose_next_submit);
        khaoz_gpu_refusal refusal{};
        ok(khaoz_gpu_submit(device.id, commands, &fence, 1, &refusal));
        check_loss(refusal, "vkQueueSubmit2");

        CHECK(khaoz_gpu_submit(device.id, commands, nullptr, 0, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_NOT_SEALED));
        CHECK(khaoz_gpu_commands_end(device.id, commands, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_NOT_RECORDING));

        // An application that never asks keeps running whole frames.
        for (uint32_t frame = 0; frame < 4; ++frame) {
            ok(khaoz_gpu_commands_begin(device.id, commands, nullptr));
            CHECK(khaoz_gpu_commands_begin(device.id, commands, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_RECORDING));
            ok(khaoz_gpu_commands_end(device.id, commands, &refusal));
            ok(khaoz_gpu_fence_reset(device.id, fence, nullptr));
            ok(khaoz_gpu_submit(device.id, commands, &fence, 1, &refusal));
            check_loss(refusal, "vkQueueSubmit2");
            ok(khaoz_gpu_device_frame_boundary(device.id, nullptr));
        }
        check_lost_device(device, staging, fence, "vkQueueSubmit2");
    }

    TEST_CASE("LossAtAWaitEndsItAndLaterCallsNameThatWait") {
        const wait_control control;
        headless device;
        const auto staging = device.buffer(KHAOZ_GPU_BUFFER_STAGING);
        const auto fence = device.fence();
        const auto commands = device.recording();
        ok(khaoz_gpu_commands_end(device.id, commands, nullptr));
        ok(khaoz_gpu_submit(device.id, commands, &fence, 1, nullptr));

        khaoz_gpu_refusal refusal{};
        control.invoke(gpu_fixture_command::lose_next_counter_read);
        uint32_t ended{};
        SUBCASE("idle wait") { ok(khaoz_gpu_device_wait(device.id, forever, &ended, &refusal)); }
        SUBCASE("fence poll") { ok(khaoz_gpu_fence_signaled(device.id, fence, &ended, &refusal)); }
        SUBCASE("frame boundary") {
            ok(khaoz_gpu_device_frame_boundary(device.id, &refusal));
            ended = 1;
        }
        CHECK(ended == 1);
        check_loss(refusal, "vkGetSemaphoreCounterValue");
        check_lost_device(device, staging, fence, "vkGetSemaphoreCounterValue");
    }

    TEST_CASE("LossAtBeginStillOpensTheList") {
        const wait_control control;
        headless device;
        const auto staging = device.buffer(KHAOZ_GPU_BUFFER_STAGING);
        const auto fence = device.fence();
        khaoz_gpu_handle commands{};
        ok(khaoz_gpu_commands_create(device.id, &commands, nullptr));
        control.invoke(gpu_fixture_command::lose_next_command_pool);
        khaoz_gpu_refusal refusal{};
        ok(khaoz_gpu_commands_begin(device.id, commands, &refusal));
        check_loss(refusal, "vkCreateCommandPool");
        ok(khaoz_gpu_commands_require_recording(device.id, commands, nullptr));
        ok(khaoz_gpu_commands_end(device.id, commands, nullptr));
        ok(khaoz_gpu_submit(device.id, commands, &fence, 1, nullptr));
        check_lost_device(device, staging, fence, "vkCreateCommandPool");
    }

    TEST_CASE("LossWhileRecordingSendsNothingMoreToTheDriver") {
        const wait_control control;
        headless device;
        const auto source = device.buffer(KHAOZ_GPU_BUFFER_VERTEX);
        const auto staging = device.buffer(KHAOZ_GPU_BUFFER_STAGING);
        const auto fence = device.fence();
        const auto commands = device.recording();
        const uint32_t value = 7;
        ok(khaoz_gpu_commands_update_buffer(device.id, commands, source, 0, &value, sizeof(value), nullptr));
        lose_at_submit(control, device);

        khaoz_gpu_refusal refusal{};
        const auto recorded = control.recorded_commands([&] {
            ok(khaoz_gpu_commands_update_buffer(device.id, commands, source, 0, &value, sizeof(value), &refusal));
            check_loss(refusal, "vkQueueSubmit2");
            ok(khaoz_gpu_commands_copy_buffer(device.id, commands, source, 0, staging, 0, 4, &refusal));
            check_loss(refusal, "vkQueueSubmit2");
            ok(khaoz_gpu_commands_set_vertex_buffer(device.id, commands, source, 0, 0, nullptr));
            const khaoz_gpu_draw_desc draw{sizeof(draw), KHAOZ_GPU_DESCRIPTOR_VERSION, 3, 1, 0, 0};
            ok(khaoz_gpu_commands_draw(device.id, commands, &draw, &refusal));
            const khaoz_gpu_dispatch_desc groups{sizeof(groups), KHAOZ_GPU_DESCRIPTOR_VERSION, 1, 1, 1};
            ok(khaoz_gpu_commands_dispatch(device.id, commands, &groups, &refusal));
            check_loss(refusal, "vkQueueSubmit2");
            ok(khaoz_gpu_commands_require_recording(device.id, commands, nullptr));
            ok(khaoz_gpu_commands_end(device.id, commands, &refusal));
            check_loss(refusal, "vkQueueSubmit2");
        });
        CHECK(recorded == 0);
        CHECK(khaoz_gpu_commands_draw(device.id, commands, nullptr, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_NOT_RECORDING));
        ok(khaoz_gpu_submit(device.id, commands, &fence, 1, &refusal));
        check_lost_device(device, staging, fence, "vkQueueSubmit2");
    }
}
