#pragma once

#include "handles.hpp"

namespace khaoz::gpu {

inline handles& registry() {
    static handles value;
    return value;
}

template <class F> khaoz_status call(khaoz_gpu_refusal* refusal, F body) noexcept {
    if (refusal != nullptr)
        *refusal = {};
    return abi::guard([&]() -> khaoz_status {
        std::lock_guard lock(registry().mutex);
        try {
            body();
            return KHAOZ_OK;
        } catch (const refusal_error& error) {
            if (refusal != nullptr)
                *refusal = error.details;
            abi::set_last_error(error.message);
            return error.status;
        }
    });
}

template <class F> khaoz_status with_device(khaoz_gpu_handle owner, khaoz_gpu_refusal* refusal, F body) noexcept {
    return call(refusal, [&] {
        auto& device = registry().device(owner);
        device.require_live();
        try {
            body(device);
        } catch (const refusal_error& error) {
            if (error.details.driver_result == VK_ERROR_DEVICE_LOST) {
                device.queue_check(VK_ERROR_DEVICE_LOST, error.message);
            }
            throw;
        }
    });
}

inline auto buffer(khaoz_gpu_handle owner, khaoz_gpu_handle id) {
    return registry().get<vulkan::buffer>(owner, id, KHAOZ_GPU_KIND_BUFFER);
}

inline auto fence(khaoz_gpu_handle owner, khaoz_gpu_handle id) {
    return registry().get<vulkan::fence>(owner, id, KHAOZ_GPU_KIND_FENCE);
}

inline auto commands(khaoz_gpu_handle owner, khaoz_gpu_handle id) {
    return registry().get<vulkan::command_list>(owner, id, KHAOZ_GPU_KIND_COMMANDS);
}

inline void require_unmapped(const vulkan::buffer& target, khaoz_gpu_handle id) {
    if (target.mapped)
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_MAPPED, "The buffer is mapped", id);
}

inline void require_staging(const vulkan::buffer& target, khaoz_gpu_handle id) {
    if (!target.staging)
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_STAGING, "The buffer requires staging usage", id);
}

struct byte_window {
    uint32_t offset;
    uint32_t length;
};

inline void require_range(const vulkan::buffer& target, khaoz_gpu_handle id, byte_window window) {
    if (window.offset > target.size || window.length > target.size - window.offset) {
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_RANGE, "The byte range exceeds the buffer", id);
    }
}

inline void require_data(const void* data, uint32_t length) {
    if (data == nullptr && length != 0) {
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT, "A nonempty span needs data");
    }
}

} // namespace khaoz::gpu
