#pragma once

#include "device.hpp"
#include "gpu/validation_delivery.hpp"

namespace khaoz::metal {

// A lost device still creates, describes and releases.
template <class F> khaoz_status with_device(khaoz_gpu_handle owner, khaoz_gpu_refusal* refusal, F body) noexcept {
    return gpu::call(refusal, [&] {
        gpu::validation_delivery::require_outside(owner);
        const auto device = device_for(owner);
        const device_activity::lease active(device->activity());
        if (!active)
            gpu::refuse(KHAOZ_ERROR_STALE_HANDLE, KHAOZ_GPU_REASON_STALE, "The Metal device is closing", owner);
        const auto pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
        body(*device);
    });
}

// A loss drops the rest of the work without a refusal. The body requires a live device after its argument checks.
template <class F> khaoz_status with_work(khaoz_gpu_handle owner, khaoz_gpu_refusal* refusal, F body) noexcept {
    return with_device(owner, refusal,
                       [&](auto& device) { gpu::end_on_loss(owner, refusal, [&] { body(device); }); });
}

template <class F> khaoz_status with_probe(khaoz_gpu_handle owner, khaoz_gpu_refusal* refusal, F body) noexcept {
    return gpu::call(refusal, [&] {
        gpu::validation_delivery::require_outside(owner);
        gpu::registry().inspect(0, owner, KHAOZ_GPU_KIND_DEVICE);
        body();
    });
}

template <class T> void clear_if_present(T* result) noexcept {
    if (result != nullptr)
        *result = {};
}

inline auto buffer_for(khaoz_gpu_handle owner, khaoz_gpu_handle id) {
    return gpu::registry().get<buffer>(owner, id, KHAOZ_GPU_KIND_BUFFER);
}

inline auto list_for(khaoz_gpu_handle owner, khaoz_gpu_handle id) {
    return gpu::registry().get<command_list>(owner, id, KHAOZ_GPU_KIND_COMMANDS);
}

inline recording& require_live_recording(const device& device, const command_list& list, khaoz_gpu_handle id) {
    auto& work = list.require_recording(id);
    device.route().require_live();
    return work;
}

inline auto fence_for(khaoz_gpu_handle owner, khaoz_gpu_handle id) {
    return gpu::registry().get<fence>(owner, id, KHAOZ_GPU_KIND_FENCE);
}

} // namespace khaoz::metal
