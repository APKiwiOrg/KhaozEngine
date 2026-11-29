#pragma once

#include "vulkan.hpp"

#include <atomic>

namespace khaoz::vulkan {

struct validation {
    std::atomic_uint32_t errors{};
    VkDebugUtilsMessengerEXT messenger{};
    khaoz_gpu_validation_sink sink{};
    void* context{};
    bool armed{};

    [[nodiscard]] VkDebugUtilsMessengerCreateInfoEXT create_info() noexcept;
    void report(VkDebugUtilsMessageSeverityFlagBitsEXT severity,
                const VkDebugUtilsMessengerCallbackDataEXT& data) noexcept;
};

inline constexpr const char* validation_layer = "VK_LAYER_KHRONOS_validation";

} // namespace khaoz::vulkan
