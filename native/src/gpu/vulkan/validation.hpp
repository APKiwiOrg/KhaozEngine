#pragma once

#include "vulkan.hpp"

#include <atomic>
#include <condition_variable>
#include <mutex>

namespace khaoz::vulkan {

void require_outside_validation(khaoz_gpu_handle owner);

struct validation {
    std::atomic_uint32_t errors{};
    VkDebugUtilsMessengerEXT messenger{};
    khaoz_gpu_validation_sink sink{};
    void* context{};
    bool armed{};

    [[nodiscard]] VkDebugUtilsMessengerCreateInfoEXT create_info() noexcept;
    void report(VkDebugUtilsMessageSeverityFlagBitsEXT severity,
                const VkDebugUtilsMessengerCallbackDataEXT& data) noexcept;
    void deliver(khaoz_gpu_handle owner, bool skip_if_busy) noexcept;
    void finish(khaoz_gpu_handle owner) noexcept;
    void reserve_teardown(khaoz_gpu_handle owner);
    void cancel_teardown() noexcept;

  private:
    struct message;
    static_assert(std::atomic<message*>::is_always_lock_free);

    void drain(khaoz_gpu_handle owner, bool finishing, bool skip_if_busy) noexcept;

    std::atomic<message*> pending_{};
    std::mutex delivery_mutex_;
    std::condition_variable delivery_finished_;
    bool delivering_{};
    bool teardown_reserved_{};
    bool closed_{};
};

inline constexpr const char* validation_layer = "VK_LAYER_KHRONOS_validation";

} // namespace khaoz::vulkan
