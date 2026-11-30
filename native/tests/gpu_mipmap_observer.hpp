#pragma once

#include <vulkan/vulkan.h>

#include <span>

namespace khaoz::gpu::test {

class mipmap_observer {
  public:
    void arm() {
        *this = {};
        armed_ = true;
    }

    void created(const VkImageViewCreateInfo& desc, VkImageView view) {
        if (!armed_ || desc.subresourceRange.levelCount <= 1)
            return;
        armed_ = false;
        view_ = view;
        image_ = desc.image;
        last_level_ = desc.subresourceRange.baseMipLevel + desc.subresourceRange.levelCount - 1;
    }

    void destroyed(VkImageView view) {
        if (view == view_) {
            view_ = VK_NULL_HANDLE;
            image_ = VK_NULL_HANDLE;
        }
    }

    bool live() const { return view_ != VK_NULL_HANDLE; }
    bool ordered() const { return ordered_; }

    void observe(std::span<const VkImageMemoryBarrier2> barriers) {
        if (image_ == VK_NULL_HANDLE)
            return;
        for (const auto& barrier : barriers) {
            const auto& range = barrier.subresourceRange;
            if (barrier.image != image_ || barrier.oldLayout != VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL ||
                barrier.newLayout != VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL || last_level_ < range.baseMipLevel ||
                last_level_ - range.baseMipLevel >= range.levelCount || range.baseArrayLayer != 0 ||
                range.layerCount == 0 || (range.aspectMask & VK_IMAGE_ASPECT_COLOR_BIT) == 0)
                continue;
            constexpr auto blit_stages = VK_PIPELINE_STAGE_2_BLIT_BIT | VK_PIPELINE_STAGE_2_ALL_TRANSFER_BIT |
                                         VK_PIPELINE_STAGE_2_ALL_COMMANDS_BIT;
            constexpr auto fragment_stages = VK_PIPELINE_STAGE_2_FRAGMENT_SHADER_BIT |
                                             VK_PIPELINE_STAGE_2_ALL_GRAPHICS_BIT |
                                             VK_PIPELINE_STAGE_2_ALL_COMMANDS_BIT;
            constexpr auto writes = VK_ACCESS_2_TRANSFER_WRITE_BIT | VK_ACCESS_2_MEMORY_WRITE_BIT;
            constexpr auto reads =
                VK_ACCESS_2_SHADER_SAMPLED_READ_BIT | VK_ACCESS_2_SHADER_READ_BIT | VK_ACCESS_2_MEMORY_READ_BIT;
            ordered_ |= barrier.srcQueueFamilyIndex == barrier.dstQueueFamilyIndex &&
                        (barrier.srcStageMask & blit_stages) != 0 && (barrier.srcAccessMask & writes) != 0 &&
                        (barrier.dstStageMask & fragment_stages) != 0 && (barrier.dstAccessMask & reads) != 0;
        }
    }

  private:
    VkImageView view_{};
    VkImage image_{};
    uint32_t last_level_{};
    bool armed_{};
    bool ordered_{};
};

} // namespace khaoz::gpu::test
