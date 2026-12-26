#pragma once

#include "gpu/presentation/window_host.hpp"
#include "vulkan.hpp"

#include <atomic>
#include <memory>
#include <optional>

namespace khaoz::vulkan {

inline constexpr uint64_t window_wait_ns = 1'000'000'000;
inline constexpr uint32_t window_sample_count = 1;

class swapchain_generation;
struct framebuffer;

struct presentation_frame {
    std::shared_ptr<swapchain_generation> generation;
    size_t acquire_slot{};
    uint32_t image_index{};
    uint64_t sequence{};
};

struct window_options {
    gpu::drawable_pixels pixels{};
    bool vsync{};
    bool capture{};

    bool operator==(const window_options& other) const noexcept {
        return pixels.width == other.pixels.width && pixels.height == other.pixels.height &&
               pixels.available == other.pixels.available && pixels.sequence == other.pixels.sequence &&
               vsync == other.vsync && capture == other.capture;
    }
};

struct window_frames {
    std::shared_ptr<swapchain_generation> generation;
    std::vector<std::shared_ptr<swapchain_generation>> retiring;
    std::shared_ptr<framebuffer> current;
    std::shared_ptr<framebuffer> orphan;
    window_options requested;
    window_options applied;
    khaoz_gpu_handle framebuffer_token{};
    uint64_t host_sequence{};
    uint64_t generation_id{};
    uint64_t sequence{};
    uint64_t acquisitions{};
    uint64_t image_submissions{};
    uint64_t presents{};
    uint64_t present_attempts{};
    VkResult present_result{VK_SUCCESS};
    uint64_t last_writer{};
    size_t next_acquire{};
    VkResult driver_result{VK_SUCCESS};
    std::optional<uint32_t> format;
    bool invalidated{};
    bool surface_lost{};
    const char* unreported_surface_loss{};
    bool capture_supported{};
    bool present_signal_queued{};
    std::atomic_bool close_pending{};
    bool owner_call_active{};
    bool queue_present_active{};

    bool recreate_pending() const noexcept { return !surface_lost && (invalidated || requested != applied); }
    bool drawable() const noexcept { return current != nullptr && !present_signal_queued && !close_pending; }
    bool copyable() const noexcept;
};

struct frame_submit_sync {
    VkSemaphore acquire{};
    VkCommandBuffer first_layout{};
};

} // namespace khaoz::vulkan
