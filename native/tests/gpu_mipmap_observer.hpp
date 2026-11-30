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

    void begin_rendering(VkCommandBuffer commands) { rendering_ = commands; }

    void end_rendering(VkCommandBuffer commands) {
        if (rendering_ == commands) {
            rendering_ = VK_NULL_HANDLE;
            ended_rendering_ = commands;
        }
    }

    void blit(VkCommandBuffer commands, VkImage image, std::span<const VkImageBlit> regions) {
        if (image == VK_NULL_HANDLE || image != image_)
            return;
        for (const auto& region : regions) {
            if (region.srcSubresource.mipLevel == 0)
                pass_broken_ = ended_rendering_ == commands && rendering_ != commands;
            if (region.srcSubresource.mipLevel == interior_level && region.srcSubresource.baseArrayLayer == 0 &&
                region.srcSubresource.layerCount == 1)
                adjacent_blits_ordered_ = adjacent_dependency_ == commands;
        }
    }

    bool pass_broken() const { return pass_broken_; }
    bool adjacent_blits_ordered() const { return adjacent_blits_ordered_; }

    void observe(VkCommandBuffer commands, std::span<const VkImageMemoryBarrier2> barriers) {
        if (image_ == VK_NULL_HANDLE)
            return;
        constexpr auto transfers =
            VK_PIPELINE_STAGE_2_BLIT_BIT | VK_PIPELINE_STAGE_2_ALL_TRANSFER_BIT | VK_PIPELINE_STAGE_2_ALL_COMMANDS_BIT;
        constexpr auto fragments = VK_PIPELINE_STAGE_2_FRAGMENT_SHADER_BIT | VK_PIPELINE_STAGE_2_ALL_GRAPHICS_BIT |
                                   VK_PIPELINE_STAGE_2_ALL_COMMANDS_BIT;
        constexpr auto writes = VK_ACCESS_2_TRANSFER_WRITE_BIT | VK_ACCESS_2_MEMORY_WRITE_BIT;
        constexpr auto transfer_reads = VK_ACCESS_2_TRANSFER_READ_BIT | VK_ACCESS_2_MEMORY_READ_BIT;
        constexpr auto shader_reads =
            VK_ACCESS_2_SHADER_SAMPLED_READ_BIT | VK_ACCESS_2_SHADER_READ_BIT | VK_ACCESS_2_MEMORY_READ_BIT;
        for (const auto& barrier : barriers) {
            const auto& range = barrier.subresourceRange;
            if (barrier.image != image_ || barrier.oldLayout != VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL ||
                barrier.srcQueueFamilyIndex != barrier.dstQueueFamilyIndex || range.baseArrayLayer != 0 ||
                range.layerCount == 0 || (range.aspectMask & VK_IMAGE_ASPECT_COLOR_BIT) == 0 ||
                (barrier.srcStageMask & transfers) == 0 || (barrier.srcAccessMask & writes) == 0)
                continue;
            if (covers(range, last_level_) && barrier.newLayout == VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL &&
                (barrier.dstStageMask & fragments) != 0 && (barrier.dstAccessMask & shader_reads) != 0)
                ordered_ = true;
            if (covers(range, interior_level) && barrier.newLayout == VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL &&
                (barrier.dstStageMask & transfers) != 0 && (barrier.dstAccessMask & transfer_reads) != 0)
                adjacent_dependency_ = commands;
        }
    }

  private:
    static bool covers(const VkImageSubresourceRange& range, uint32_t mip) {
        return mip >= range.baseMipLevel && mip - range.baseMipLevel < range.levelCount;
    }

    static constexpr uint32_t interior_level = 1;
    VkImageView view_{};
    VkImage image_{};
    VkCommandBuffer rendering_{};
    VkCommandBuffer ended_rendering_{};
    VkCommandBuffer adjacent_dependency_{};
    uint32_t last_level_{};
    bool armed_{};
    bool ordered_{};
    bool pass_broken_{};
    bool adjacent_blits_ordered_{};
};

} // namespace khaoz::gpu::test
