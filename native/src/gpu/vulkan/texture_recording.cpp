#include "device.hpp"
#include "texture.hpp"

#include <algorithm>

namespace khaoz::vulkan {
namespace {

struct layout_change {
    VkImageLayout before;
    VkImageLayout after;
};

VkImageMemoryBarrier2 layout_barrier(const texture& target, VkImageSubresourceRange range, layout_change layout) {
    auto barrier = info<VkImageMemoryBarrier2>(VK_STRUCTURE_TYPE_IMAGE_MEMORY_BARRIER_2);
    barrier.image = target.handle;
    barrier.subresourceRange = range;
    barrier.srcQueueFamilyIndex = barrier.dstQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED;
    barrier.oldLayout = layout.before;
    barrier.newLayout = layout.after;
    if (layout.before != VK_IMAGE_LAYOUT_UNDEFINED) {
        barrier.srcStageMask = VK_PIPELINE_STAGE_2_ALL_COMMANDS_BIT;
        barrier.srcAccessMask = VK_ACCESS_2_MEMORY_READ_BIT | VK_ACCESS_2_MEMORY_WRITE_BIT;
    }
    barrier.dstStageMask = VK_PIPELINE_STAGE_2_ALL_COMMANDS_BIT;
    barrier.dstAccessMask = VK_ACCESS_2_MEMORY_READ_BIT | VK_ACCESS_2_MEMORY_WRITE_BIT;
    return barrier;
}

void apply(const device& owner, VkCommandBuffer commands, std::span<const VkImageMemoryBarrier2> barriers) {
    if (barriers.empty())
        return;
    auto dependency = info<VkDependencyInfo>(VK_STRUCTURE_TYPE_DEPENDENCY_INFO);
    dependency.imageMemoryBarrierCount = static_cast<uint32_t>(barriers.size());
    dependency.pImageMemoryBarriers = barriers.data();
    owner.api.vkCmdPipelineBarrier2(commands, &dependency);
}

VkImageSubresourceRange subresource_range(texture_plane plane) {
    return {VK_IMAGE_ASPECT_COLOR_BIT, plane.mip, 1, plane.layer, 1};
}

VkBufferImageCopy staged_region(const texture& image, texture_plane plane, VkExtent2D extent, const texture& staging,
                                texture_plane staging_plane) {
    const auto layout = staging.layout(staging_plane);
    VkBufferImageCopy region{};
    region.bufferOffset = layout.offset;
    region.bufferRowLength = layout.row_pitch / staging.texel_bytes();
    region.imageSubresource = image.subresource(plane);
    region.imageExtent = {extent.width, extent.height, 1};
    return region;
}

} // namespace

void recording::initialize(const std::shared_ptr<texture>& target) {
    textures_.push_back(target);
    const VkImageSubresourceRange range{VK_IMAGE_ASPECT_COLOR_BIT, 0, target->desc.mip_levels, 0, target->layers};
    const auto barrier = layout_barrier(*target, range, {VK_IMAGE_LAYOUT_UNDEFINED, target->resting});
    apply(owner_, commands, {&barrier, 1});
}

void recording::upload_texture(const std::shared_ptr<texture>& target, texture_plane plane, VkOffset2D offset,
                               VkExtent2D extent, const void* data, uint32_t length) {
    textures_.push_back(target);
    const auto start = stage({static_cast<const std::byte*>(data), length}, std::max(4u, target->texel_bytes()));
    VkBufferImageCopy region{};
    region.bufferOffset = start;
    region.imageSubresource = target->subresource(plane);
    region.imageOffset = {offset.x, offset.y, 0};
    region.imageExtent = {extent.width, extent.height, 1};
    const auto range = subresource_range(plane);
    const auto before = layout_barrier(*target, range, {target->resting, VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL});
    const auto after = layout_barrier(*target, range, {VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, target->resting});
    apply(owner_, commands, {&before, 1});
    owner_.api.vkCmdCopyBufferToImage(commands, upload_chunks_.back()->handle, target->handle,
                                      VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, 1, &region);
    apply(owner_, commands, {&after, 1});
}

void recording::retain_textures(const std::shared_ptr<texture>& source, const std::shared_ptr<texture>& target) {
    textures_.insert(textures_.end(), {source, target});
    if (source->staging != nullptr)
        buffers.push_back(source->staging);
    if (target->staging != nullptr)
        buffers.push_back(target->staging);
}

void recording::copy_texture(const texture& source, texture_plane source_plane, const texture& target,
                             texture_plane target_plane, VkExtent2D extent) {
    constexpr auto read = VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL;
    constexpr auto write = VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL;
    const auto src_range = subresource_range(source_plane);
    const auto dst_range = subresource_range(target_plane);
    std::array<VkImageMemoryBarrier2, 2> enter{}, leave{};
    size_t count{};
    if (source.handle != VK_NULL_HANDLE) {
        enter[count] = layout_barrier(source, src_range, {source.resting, read});
        leave[count++] = layout_barrier(source, src_range, {read, source.resting});
    }
    if (target.handle != VK_NULL_HANDLE) {
        enter[count] = layout_barrier(target, dst_range, {target.resting, write});
        leave[count++] = layout_barrier(target, dst_range, {write, target.resting});
    }
    apply(owner_, commands, {enter.data(), count});

    if (source.staging != nullptr && target.staging != nullptr) {
        const auto a = source.layout(source_plane);
        const auto b = target.layout(target_plane);
        const auto width_bytes = extent.width * source.texel_bytes();
        if (width_bytes == a.row_pitch && width_bytes == b.row_pitch) {
            const VkBufferCopy region{a.offset, b.offset, uint64_t{width_bytes} * extent.height};
            owner_.api.vkCmdCopyBuffer(commands, source.staging->handle, target.staging->handle, 1, &region);
        } else {
            for (uint32_t row = 0; row < extent.height; ++row) {
                const VkBufferCopy region{a.offset + uint64_t{row} * a.row_pitch,
                                          b.offset + uint64_t{row} * b.row_pitch, width_bytes};
                owner_.api.vkCmdCopyBuffer(commands, source.staging->handle, target.staging->handle, 1, &region);
            }
        }
    } else if (source.staging != nullptr) {
        const auto region = staged_region(target, target_plane, extent, source, source_plane);
        owner_.api.vkCmdCopyBufferToImage(commands, source.staging->handle, target.handle, write, 1, &region);
    } else if (target.staging != nullptr) {
        const auto region = staged_region(source, source_plane, extent, target, target_plane);
        owner_.api.vkCmdCopyImageToBuffer(commands, source.handle, read, target.staging->handle, 1, &region);
    } else {
        VkImageCopy region{};
        region.srcSubresource = source.subresource(source_plane);
        region.dstSubresource = target.subresource(target_plane);
        region.extent = {extent.width, extent.height, 1};
        owner_.api.vkCmdCopyImage(commands, source.handle, read, target.handle, write, 1, &region);
    }
    apply(owner_, commands, {leave.data(), count});
    if (target.staging != nullptr || source.staging != nullptr)
        transfer_barrier();
}

} // namespace khaoz::vulkan
