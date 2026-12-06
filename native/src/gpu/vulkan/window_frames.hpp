#pragma once

#include "vulkan.hpp"

#include <memory>

namespace khaoz::vulkan {

class swapchain_generation;
struct framebuffer;

struct presentation_frame {
    std::shared_ptr<swapchain_generation> generation;
    size_t acquire_slot{};
    uint32_t image_index{};
    uint64_t sequence{};
};

struct window_frames {
    std::shared_ptr<swapchain_generation> generation;
    std::shared_ptr<framebuffer> current;
    khaoz_gpu_handle framebuffer_token{};
    uint64_t sequence{};
    uint64_t acquisitions{};
    uint64_t image_submissions{};
    uint64_t presents{};
    uint64_t last_writer{};
    size_t next_acquire{};
    VkResult terminal_failure{VK_SUCCESS};
    bool vsync{};
    bool owner_call_active{};
    bool queue_present_active{};
};

struct frame_submit_sync {
    VkSemaphore acquire{};
    VkCommandBuffer first_layout{};
};

} // namespace khaoz::vulkan
