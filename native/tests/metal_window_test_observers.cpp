#include "metal_window_fixture.hpp"

#include "gpu/metal/device.hpp"
#include "gpu_metal_checkpoint_gate.hpp"

#include <limits>
#include <thread>

using namespace khaoz::metal;

metal_test_close_result khaoz_test_metal_close_before_drawable(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                               const khaoz_gpu_color_clear_desc& clear) {
    const auto device = device_for(owner);
    const completion_checkpoint_test_gate before_host(device->test_checkpoints().before_drawable_host);
    const auto close_waiting = dispatch_semaphore_create(0);
    completion_wait_test_access::observe_close(device->activity(), close_waiting);

    metal_test_close_result result;
    std::jthread writer(
        [&] { result.write = khaoz_gpu_commands_clear_color(owner, commands, &clear, &result.refusal); });
    before_host.wait_until_entered();
    std::jthread resume_writer([&] {
        dispatch_semaphore_wait(close_waiting, DISPATCH_TIME_FOREVER);
        before_host.release();
    });
    result.close = khaoz_gpu_device_destroy(owner, nullptr);
    resume_writer.join();
    writer.join();
    dispatch_release(close_waiting);
    return result;
}

bool khaoz_test_metal_wait_present_buffer(khaoz_gpu_handle owner) {
    return khaoz_test_metal_wait_present(owner, nullptr) == KHAOZ_OK;
}

bool khaoz_test_metal_wait_while_present_held(khaoz_gpu_handle owner, void* gate) {
    const auto present = device_for(owner)->latest_present();
    if (!present)
        return false;
    const auto entered = dispatch_semaphore_create(0);
    completion_wait_test_access::observe(present->buffer_completed, entered);
    std::atomic_bool returned{};
    bool waited{};
    std::jthread release_if_waiting([&] {
        dispatch_semaphore_wait(entered, DISPATCH_TIME_FOREVER);
        if (!returned.load()) {
            waited = true;
            static_cast<MTL::SharedEvent*>(gate)->setSignaledValue(1);
        }
    });
    uint32_t completed{};
    const auto status = khaoz_gpu_device_wait(owner, std::numeric_limits<uint64_t>::max(), &completed, nullptr);
    returned = true;
    dispatch_semaphore_signal(entered);
    release_if_waiting.join();
    completion_wait_test_access::observe(present->buffer_completed, nullptr);
    dispatch_release(entered);
    return status == KHAOZ_OK && completed == 1 && !waited;
}
