#include "metal_window_fixture.hpp"

#include "gpu/metal/device.hpp"
#include "gpu_metal_checkpoint_gate.hpp"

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
    const auto present = device_for(owner)->latest_present();
    return present && present->buffer_completed.wait(DISPATCH_TIME_FOREVER);
}
