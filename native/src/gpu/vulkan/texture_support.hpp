#pragma once

#include "pixel_format.hpp"

#include <compare>
#include <map>

namespace khaoz::vulkan {

class texture_support {
  public:
    void probe(const VolkInstanceTable& api, VkPhysicalDevice physical);
    bool admits(const VkImageCreateInfo& image) const;
    bool supports_linear_blit(VkFormat format) const;
    VkImageFormatProperties attachment_properties(VkFormat format, uint32_t usage) const;

  private:
    struct image_profile {
        VkFormat format;
        VkImageUsageFlags usage;
        VkImageCreateFlags flags;

        auto operator<=>(const image_profile&) const = default;
    };

    struct image_limits {
        VkResult status;
        VkImageFormatProperties properties;
    };

    VkImageFormatProperties properties(image_profile profile) const;
    std::map<image_profile, image_limits> images_;
    std::map<VkFormat, bool> linear_blits_;
};

} // namespace khaoz::vulkan
