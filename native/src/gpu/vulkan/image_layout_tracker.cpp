#include "image_layout_tracker.hpp"

#include <algorithm>
#include <bit>

namespace khaoz::vulkan {
namespace {

struct layout_change {
    VkImageLayout before;
    VkImageLayout after;
};

VkImageMemoryBarrier2 barrier(VkImage image, VkImageSubresourceRange range, layout_change layout) {
    auto result = info<VkImageMemoryBarrier2>(VK_STRUCTURE_TYPE_IMAGE_MEMORY_BARRIER_2);
    result.image = image;
    result.subresourceRange = range;
    result.srcQueueFamilyIndex = result.dstQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED;
    result.oldLayout = layout.before;
    result.newLayout = layout.after;
    if (layout.before != VK_IMAGE_LAYOUT_UNDEFINED) {
        result.srcStageMask = VK_PIPELINE_STAGE_2_ALL_COMMANDS_BIT;
        result.srcAccessMask = VK_ACCESS_2_MEMORY_READ_BIT | VK_ACCESS_2_MEMORY_WRITE_BIT;
    }
    result.dstStageMask = VK_PIPELINE_STAGE_2_ALL_COMMANDS_BIT;
    result.dstAccessMask = VK_ACCESS_2_MEMORY_READ_BIT | VK_ACCESS_2_MEMORY_WRITE_BIT;
    return result;
}

} // namespace

size_t image_layout_tracker::subresource_hash::operator()(const subresource& key) const noexcept {
    size_t value{};
    for (const auto component : {key.aspect, key.mip, key.layer}) {
        value ^= std::hash<uint32_t>{}(component) + 0x9e3779b9u + (value << 6u) + (value >> 2u);
    }
    return value;
}

void image_layout_tracker::emit(VkCommandBuffer commands, uint32_t count, const VkImageMemoryBarrier2* barriers) const {
    if (count == 0)
        return;
    auto dependency = info<VkDependencyInfo>(VK_STRUCTURE_TYPE_DEPENDENCY_INFO);
    dependency.imageMemoryBarrierCount = count;
    dependency.pImageMemoryBarriers = barriers;
    api_.vkCmdPipelineBarrier2(commands, &dependency);
}

void image_layout_tracker::initialize(VkCommandBuffer commands, const tracked_image_range& image) const {
    const auto change = barrier(image.handle, image.range, {VK_IMAGE_LAYOUT_UNDEFINED, image.resting});
    emit(commands, 1, &change);
}

void image_layout_tracker::finish_initialization(VkCommandBuffer commands, const tracked_image_range& image,
                                                 VkImageLayout initial) const {
    const auto change = barrier(image.handle, image.range, {initial, image.resting});
    emit(commands, 1, &change);
}

void image_layout_tracker::transition(VkCommandBuffer commands, const tracked_image_range& image, image_use use) {
    barriers_.clear();
    const auto& range = image.range;
    auto& cells = layouts_[image.handle];
    constexpr VkImageAspectFlags depth_stencil = VK_IMAGE_ASPECT_DEPTH_BIT | VK_IMAGE_ASPECT_STENCIL_BIT;
    for (auto remaining = range.aspectMask; remaining != 0;) {
        const auto aspect = (remaining & depth_stencil) == depth_stencil ? depth_stencil : std::bit_floor(remaining);
        remaining &= ~aspect;
        for (uint32_t mip = range.baseMipLevel; mip - range.baseMipLevel < range.levelCount; ++mip) {
            for (uint32_t layer = range.baseArrayLayer; layer - range.baseArrayLayer < range.layerCount; ++layer) {
                const subresource key{aspect, mip, layer};
                auto current = cells.find(key);
                const auto before = current == cells.end() ? image.resting : current->second.current;
                if (before == use.layout && !use.order_same_layout)
                    continue;
                if (current == cells.end())
                    cells.emplace(key, layout_state{before, image.resting});
                barriers_.push_back(barrier(image.handle, {aspect, mip, 1, layer, 1}, {before, use.layout}));
            }
        }
    }
    emit(commands, static_cast<uint32_t>(barriers_.size()), barriers_.data());
    for (const auto& change : barriers_) {
        const auto& cell = change.subresourceRange;
        cells.at({cell.aspectMask, cell.baseMipLevel, cell.baseArrayLayer}).current = use.layout;
    }
}

bool image_layout_tracker::needs_layout(const tracked_image_range& image, VkImageLayout layout) const {
    const auto found = layouts_.find(image.handle);
    if (found == layouts_.end())
        return image.resting != layout;
    const auto& range = image.range;
    uint64_t matching{};
    for (const auto& [cell, state] : found->second) {
        if ((cell.aspect & range.aspectMask) == 0 || cell.mip < range.baseMipLevel ||
            cell.mip - range.baseMipLevel >= range.levelCount || cell.layer < range.baseArrayLayer ||
            cell.layer - range.baseArrayLayer >= range.layerCount)
            continue;
        if (state.current != layout)
            return true;
        ++matching;
    }
    return image.resting != layout && matching < uint64_t{range.levelCount} * range.layerCount;
}

void image_layout_tracker::restore(VkCommandBuffer commands) {
    barriers_.clear();
    for (const auto& [image, cells] : layouts_) {
        for (const auto& [key, state] : cells) {
            if (state.current != state.resting) {
                barriers_.push_back(
                    barrier(image, {key.aspect, key.mip, 1, key.layer, 1}, {state.current, state.resting}));
            }
        }
    }
    emit(commands, static_cast<uint32_t>(barriers_.size()), barriers_.data());
    layouts_.clear();
}

} // namespace khaoz::vulkan
