#pragma once

#include "device.hpp"
#include "gpu/dispatch.hpp"
#include "gpu/handles.hpp"

namespace khaoz::vulkan {

inline auto device_for(khaoz_gpu_handle id) { return gpu::registry().get<device>(0, id, KHAOZ_GPU_KIND_DEVICE); }

inline auto try_device_for(khaoz_gpu_handle id) {
    return gpu::registry().try_get<device>(0, id, KHAOZ_GPU_KIND_DEVICE);
}

struct deliver_validation_on_exit {
    device& owner;
    ~deliver_validation_on_exit() { owner.deliver_validation(); }
};

template <class F> void translate_device_loss(device& owner, F body) {
    try {
        body();
    } catch (const gpu::refusal_error& error) {
        if (error.details.driver_result == VK_ERROR_DEVICE_LOST)
            owner.queue_check(VK_ERROR_DEVICE_LOST, error.message);
        throw;
    }
}

template <class F> khaoz_status with_device(khaoz_gpu_handle owner, khaoz_gpu_refusal* refusal, F body) noexcept {
    return gpu::call(refusal, [&] {
        const auto device = device_for(owner);
        const deliver_validation_on_exit delivery{*device};
        std::unique_lock lock(device->mutex);
        device->require_live();
        translate_device_loss(*device, [&] { body(*device, lock); });
    });
}

inline auto buffer_for(khaoz_gpu_handle owner, khaoz_gpu_handle id) {
    return gpu::registry().get<buffer>(owner, id, KHAOZ_GPU_KIND_BUFFER);
}

inline auto fence_for(khaoz_gpu_handle owner, khaoz_gpu_handle id) {
    return gpu::registry().get<fence>(owner, id, KHAOZ_GPU_KIND_FENCE);
}

inline auto commands_for(khaoz_gpu_handle owner, khaoz_gpu_handle id) {
    return gpu::registry().get<command_list>(owner, id, KHAOZ_GPU_KIND_COMMANDS);
}

inline void require_unmapped(const buffer& target, khaoz_gpu_handle id) {
    if (target.mapped)
        gpu::refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_MAPPED, "The buffer is mapped", id);
}

inline void require_staging(const buffer& target, khaoz_gpu_handle id) {
    if (!target.staging)
        gpu::refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_STAGING, "The buffer requires staging usage", id);
}

} // namespace khaoz::vulkan
