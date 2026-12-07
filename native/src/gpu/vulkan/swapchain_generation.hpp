#pragma once

#include "gpu/presentation/window_host.hpp"
#include "vulkan.hpp"

#include <memory>
#include <optional>

namespace khaoz::vulkan {

class device;
class recording;
struct window_options;

struct swapchain_image {
    VkImage image{};
    VkImageView view{};
    VkSemaphore rendered{};
    VkFence presented{};
    std::shared_ptr<recording> initializer;
    bool initialized{};
    bool present_pending{};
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

    void open(const VolkInstanceTable& instance_api, VkSurfaceKHR surface, const window_options& options,
              std::optional<uint32_t> stable_format, swapchain_generation* old);
    VkResult complete_presents(uint64_t timeout);

    VkSwapchainKHR handle{};
    VkExtent2D extent{};
    uint32_t format{};
    VkPresentModeKHR present_mode{};
    std::vector<VkPresentModeKHR> supported_modes;
    std::optional<bool> capture_supported;
    bool capture_enabled{};
    bool driver_retired{};
    uint64_t graphics_through{};
    std::vector<swapchain_image> images;
    std::vector<swapchain_acquire_slot> acquires;

  private:
    device& owner_;
};

inline constexpr VkImageSubresourceRange swapchain_color_range{VK_IMAGE_ASPECT_COLOR_BIT, 0, 1, 0, 1};

} // namespace khaoz::vulkan
