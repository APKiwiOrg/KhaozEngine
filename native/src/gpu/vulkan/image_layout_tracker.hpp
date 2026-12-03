#pragma once

#include "vulkan.hpp"

#include <unordered_map>

namespace khaoz::vulkan {

struct tracked_image_range {
    VkImage handle;
    VkImageSubresourceRange range; // Depth and stencil share a range on coupled images.
    VkImageLayout resting;
};

struct image_use {
    VkImageLayout layout;
    bool order_same_layout{};
};

class image_layout_tracker {
  public:
    explicit image_layout_tracker(const VolkDeviceTable& api) : api_(api) {}

    void initialize(VkCommandBuffer commands, const tracked_image_range& image) const;
    void finish_initialization(VkCommandBuffer commands, const tracked_image_range& image, VkImageLayout initial) const;
    void transition(VkCommandBuffer commands, const tracked_image_range& image, image_use use);
    bool needs_layout(const tracked_image_range& image, VkImageLayout layout) const;
    void restore(VkCommandBuffer commands);

  private:
    struct subresource {
        VkImageAspectFlags aspect;
        uint32_t mip;
        uint32_t layer;

        bool operator==(const subresource&) const = default;
    };

    struct subresource_hash {
        size_t operator()(const subresource& key) const noexcept;
    };

    struct layout_state {
        VkImageLayout current;
        VkImageLayout resting;
    };

    void emit(VkCommandBuffer commands, uint32_t count, const VkImageMemoryBarrier2* barriers) const;

    const VolkDeviceTable& api_;
    using subresource_layouts = std::unordered_map<subresource, layout_state, subresource_hash>;
    std::unordered_map<VkImage, subresource_layouts> layouts_;
    std::vector<VkImageMemoryBarrier2> barriers_;
};

} // namespace khaoz::vulkan
