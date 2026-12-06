#pragma once

#include "gpu/presentation/window_host.hpp"
#include "vulkan.hpp"

#include <memory>

namespace khaoz::vulkan {

class device;
class recording;
struct surface_admission;

struct swapchain_image {
    VkImage image{};
    VkImageView view{};
    VkSemaphore rendered{};
    std::shared_ptr<recording> initializer;
    bool initialized{};
};

struct swapchain_acquire_slot {
    VkSemaphore semaphore{};
    uint64_t consumed_at{};
};

class swapchain_generation {
  public:
    explicit swapchain_generation(device& owner) : owner_(owner) {}
    ~swapchain_generation();
    swapchain_generation(const swapchain_generation&) = delete;
    swapchain_generation& operator=(const swapchain_generation&) = delete;

    void open(const VolkInstanceTable& instance_api, VkSurfaceKHR surface, gpu::drawable_pixels pixels, bool vsync,
              const surface_admission& queues);

    VkSwapchainKHR handle{};
    VkExtent2D extent{};
    uint32_t format{};
    bool capture_supported{};
    std::vector<swapchain_image> images;
    std::vector<swapchain_acquire_slot> acquires;

  private:
    device& owner_;
};

inline constexpr VkImageSubresourceRange swapchain_color_range{VK_IMAGE_ASPECT_COLOR_BIT, 0, 1, 0, 1};

} // namespace khaoz::vulkan
