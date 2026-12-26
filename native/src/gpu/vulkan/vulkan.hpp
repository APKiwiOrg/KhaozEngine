#pragma once

#include "gpu/abi.hpp"

#include <volk.h>

#include <vector>

namespace khaoz::vulkan {

inline constexpr uint32_t api_version = VK_API_VERSION_1_3;

template <class T> T info(VkStructureType type) {
    T value{};
    value.sType = type;
    return value;
}

template <class T, class Query> VkResult enumerate(std::vector<T>& items, Query query) {
    VkResult result{};
    do {
        uint32_t count{};
        result = query(&count, static_cast<T*>(nullptr));
        if (result != VK_SUCCESS || count == 0) {
            items.clear();
            return result;
        }
        items.resize(count);
        result = query(&count, items.data());
        items.resize(count);
    } while (result == VK_INCOMPLETE);
    return result;
}

struct driver_call {
    const char* name;
    const char* diagnostic;
};

inline void check(VkResult result, driver_call call, khaoz_gpu_reason reason = KHAOZ_GPU_REASON_DRIVER) {
    if (result == VK_SUCCESS) {
        return;
    }
    if (result == VK_ERROR_OUT_OF_HOST_MEMORY || result == VK_ERROR_OUT_OF_DEVICE_MEMORY) {
        gpu::refuse_driver(KHAOZ_ERROR_OUT_OF_MEMORY, reason, call.diagnostic, result, call.name);
    }
    gpu::refuse_driver(KHAOZ_ERROR_INTERNAL, reason, call.diagnostic, result, call.name);
}

template <class T, class Create> void create_handle(T& handle, Create create, driver_call call) {
    T pending{};
    check(create(&pending), call);
    handle = pending;
}

} // namespace khaoz::vulkan
