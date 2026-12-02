#pragma once

#include "vulkan.hpp"

namespace khaoz::vulkan {

struct pixel_format {
    VkFormat format;
    uint32_t bytes;
};

inline pixel_format find_color_format(uint32_t format) {
    using gpu::abi_u32;
    switch (format) {
    case abi_u32(KHAOZ_GPU_FORMAT_RGBA8_UNORM):
        return {VK_FORMAT_R8G8B8A8_UNORM, 4};
    case abi_u32(KHAOZ_GPU_FORMAT_R32_FLOAT):
        return {VK_FORMAT_R32_SFLOAT, 4};
    case abi_u32(KHAOZ_GPU_FORMAT_R8_UNORM):
        return {VK_FORMAT_R8_UNORM, 1};
    case abi_u32(KHAOZ_GPU_FORMAT_BGRA8_UNORM):
        return {VK_FORMAT_B8G8R8A8_UNORM, 4};
    case abi_u32(KHAOZ_GPU_FORMAT_RGBA16_FLOAT):
        return {VK_FORMAT_R16G16B16A16_SFLOAT, 8};
    case abi_u32(KHAOZ_GPU_FORMAT_RG16_FLOAT):
        return {VK_FORMAT_R16G16_SFLOAT, 4};
    case abi_u32(KHAOZ_GPU_FORMAT_RGBA32_FLOAT):
        return {VK_FORMAT_R32G32B32A32_SFLOAT, 16};
    default:
        return {VK_FORMAT_UNDEFINED, 0};
    }
}

inline VkFormat find_depth_format(uint32_t format) {
    using gpu::abi_u32;
    switch (format) {
    case abi_u32(KHAOZ_GPU_FORMAT_R32_FLOAT):
        return VK_FORMAT_D32_SFLOAT;
    case abi_u32(KHAOZ_GPU_FORMAT_D32_FLOAT_S8_UINT):
        return VK_FORMAT_D32_SFLOAT_S8_UINT;
    case abi_u32(KHAOZ_GPU_FORMAT_D24_UNORM_S8_UINT):
        return VK_FORMAT_D24_UNORM_S8_UINT;
    default:
        return VK_FORMAT_UNDEFINED;
    }
}

inline bool combined_depth_format(uint32_t format) noexcept {
    return format == gpu::abi_u32(KHAOZ_GPU_FORMAT_D24_UNORM_S8_UINT) ||
           format == gpu::abi_u32(KHAOZ_GPU_FORMAT_D32_FLOAT_S8_UINT);
}

inline uint32_t depth_staging_bytes(uint32_t format) noexcept {
    return format == gpu::abi_u32(KHAOZ_GPU_FORMAT_D32_FLOAT_S8_UINT) ? 5u : 4u;
}

inline VkImageAspectFlags depth_aspects(VkFormat format) {
    const auto depth = gpu::abi_u32(VK_IMAGE_ASPECT_DEPTH_BIT);
    if (format == VK_FORMAT_D32_SFLOAT_S8_UINT || format == VK_FORMAT_D24_UNORM_S8_UINT)
        return depth | gpu::abi_u32(VK_IMAGE_ASPECT_STENCIL_BIT);
    return depth;
}

inline bool sampled_texture(uint32_t usage) noexcept {
    using gpu::abi_u32;
    return (usage & (abi_u32(KHAOZ_GPU_TEXTURE_SAMPLED) | abi_u32(KHAOZ_GPU_TEXTURE_GENERATE_MIPMAPS))) != 0;
}

inline VkImageUsageFlags texture_image_usage(uint32_t usage) {
    using gpu::abi_u32;
    VkImageUsageFlags result = abi_u32(VK_IMAGE_USAGE_TRANSFER_SRC_BIT) | abi_u32(VK_IMAGE_USAGE_TRANSFER_DST_BIT);
    if ((usage & abi_u32(KHAOZ_GPU_TEXTURE_DEPTH_STENCIL)) != 0)
        result |= abi_u32(VK_IMAGE_USAGE_DEPTH_STENCIL_ATTACHMENT_BIT);
    if ((usage & abi_u32(KHAOZ_GPU_TEXTURE_RENDER_TARGET)) != 0)
        result |= abi_u32(VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT);
    if ((usage & abi_u32(KHAOZ_GPU_TEXTURE_STORAGE)) != 0)
        result |= abi_u32(VK_IMAGE_USAGE_STORAGE_BIT);
    if (sampled_texture(usage))
        result |= abi_u32(VK_IMAGE_USAGE_SAMPLED_BIT);
    return result;
}

} // namespace khaoz::vulkan
