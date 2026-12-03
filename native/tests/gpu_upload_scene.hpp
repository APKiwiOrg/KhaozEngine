#pragma once

#include "gpu_wait_control.hpp"

#include <future>

namespace khaoz::gpu::test {

struct upload_scene {
    wait_control control;
    headless device;
    khaoz_gpu_handle target = device.buffer(KHAOZ_GPU_BUFFER_VERTEX);

    khaoz_status update(khaoz_gpu_handle destination) const {
        const uint32_t value = 17;
        return khaoz_gpu_buffer_update(device.id, destination, 0, &value, sizeof(value), nullptr);
    }

    auto park_rejection(gpu_fixture_command rejection) {
        control.invoke(rejection);
        control.invoke(gpu_fixture_command::hold_submit);
        auto pending = std::async(std::launch::async, [this] {
            const auto status = update(target);
            control.invoke(gpu_fixture_command::update_returned);
            return status;
        });
        control.invoke(gpu_fixture_command::await_submit);
        return pending;
    }
};

} // namespace khaoz::gpu::test
