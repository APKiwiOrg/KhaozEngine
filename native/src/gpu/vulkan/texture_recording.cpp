#include "device.hpp"
#include "texture.hpp"

#include <algorithm>

namespace khaoz::vulkan {
namespace {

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
    retain(target);
    const VkImageSubresourceRange range{target->aspects, 0, target->desc.mip_levels, 0, target->layers};
    constexpr auto color = gpu::abi_u32(KHAOZ_GPU_TEXTURE_RENDER_TARGET);
    constexpr auto depth = gpu::abi_u32(KHAOZ_GPU_TEXTURE_DEPTH_STENCIL);
    if ((target->desc.usage & (color | depth)) == 0) {
        layouts_.initialize(commands, {target->handle, range, target->resting});
        return;
    }

    constexpr auto clear_layout = VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL;
    layouts_.initialize(commands, {target->handle, range, clear_layout});
    if ((target->desc.usage & depth) != 0) {
        const VkClearDepthStencilValue clear{};
        owner_.api.vkCmdClearDepthStencilImage(commands, target->handle, clear_layout, &clear, 1, &range);
    } else {
        const VkClearColorValue clear{};
        owner_.api.vkCmdClearColorImage(commands, target->handle, clear_layout, &clear, 1, &range);
    }
    layouts_.finish_initialization(commands, {target->handle, range, target->resting}, clear_layout);
}

void recording::transition_texture(const texture& target, VkImageSubresourceRange range, image_use use) {
    layouts_.transition(commands, {target.handle, range, target.resting}, use);
}

void recording::upload_texture(const std::shared_ptr<texture>& target, texture_plane plane, VkOffset2D offset,
                               VkExtent2D extent, const void* data, uint32_t length) {
    retain(target);
    const auto start = stage({static_cast<const std::byte*>(data), length}, std::max(4u, target->texel_bytes()));
    VkBufferImageCopy region{};
    region.bufferOffset = start;
    region.imageSubresource = target->subresource(plane);
    region.imageOffset = {offset.x, offset.y, 0};
    region.imageExtent = {extent.width, extent.height, 1};
    transition_texture(*target, subresource_range(plane), {VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, true});
    owner_.api.vkCmdCopyBufferToImage(commands, upload_chunks_.back()->handle, target->handle,
                                      VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, 1, &region);
}

void recording::retain_texture(const std::shared_ptr<texture>& resource) {
    retain(resource);
    if (resource->staging != nullptr)
        buffers.push_back(resource->staging);
}

void recording::copy_texture(const texture& source, texture_plane source_plane, const texture& target,
                             texture_plane target_plane, VkExtent2D extent) {
    finish_rendering();
    constexpr auto read = VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL;
    constexpr auto write = VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL;
    if (source.handle != VK_NULL_HANDLE)
        transition_texture(source, subresource_range(source_plane), {read});
    if (target.handle != VK_NULL_HANDLE)
        transition_texture(target, subresource_range(target_plane), {write, true});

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
    if (target.staging != nullptr || source.staging != nullptr)
        transfer_barrier();
}

} // namespace khaoz::vulkan
