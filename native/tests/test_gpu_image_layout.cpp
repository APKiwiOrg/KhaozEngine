#include <doctest/doctest.h>

#include "gpu/vulkan/image_layout_tracker.hpp"

struct VkCommandBuffer_T {
    std::vector<VkImageMemoryBarrier2> barriers;
};

namespace {

VKAPI_ATTR void VKAPI_CALL capture(VkCommandBuffer commands, const VkDependencyInfo* dependency) {
    const auto* first = dependency->pImageMemoryBarriers;
    commands->barriers.assign(first, first + dependency->imageMemoryBarrierCount);
}

} // namespace

TEST_SUITE("GpuAbi") {
    TEST_CASE("LayoutTrackerKeepsDepthStencilCoupled") {
        VkImageAspectFlags aspects{};
        auto attachment = VK_IMAGE_LAYOUT_UNDEFINED;
        SUBCASE("depth and stencil share a barrier") {
            aspects = VK_IMAGE_ASPECT_DEPTH_BIT | VK_IMAGE_ASPECT_STENCIL_BIT;
            attachment = VK_IMAGE_LAYOUT_DEPTH_STENCIL_ATTACHMENT_OPTIMAL;
        }
        SUBCASE("color uses its original aspect") {
            aspects = VK_IMAGE_ASPECT_COLOR_BIT;
            attachment = VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL;
        }

        VolkDeviceTable api{};
        api.vkCmdPipelineBarrier2 = capture;
        khaoz::vulkan::image_layout_tracker tracker(api);
        VkCommandBuffer_T commands{};
        const khaoz::vulkan::tracked_image_range image{VK_NULL_HANDLE, {aspects, 2, 1, 3, 1}, VK_IMAGE_LAYOUT_GENERAL};
        tracker.transition(&commands, image, {attachment});
        REQUIRE(commands.barriers.size() == 1);
        CHECK(commands.barriers.front().subresourceRange.aspectMask == aspects);
        CHECK(commands.barriers.front().subresourceRange.baseMipLevel == 2);
        CHECK(commands.barriers.front().subresourceRange.baseArrayLayer == 3);
        CHECK(commands.barriers.front().oldLayout == image.resting);
        CHECK(commands.barriers.front().newLayout == attachment);

        commands.barriers.clear();
        tracker.restore(&commands);
        REQUIRE(commands.barriers.size() == 1);
        CHECK(commands.barriers.front().subresourceRange.aspectMask == aspects);
        CHECK(commands.barriers.front().oldLayout == attachment);
        CHECK(commands.barriers.front().newLayout == image.resting);
    }
}
