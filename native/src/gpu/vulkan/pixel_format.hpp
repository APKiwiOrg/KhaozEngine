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

} // namespace khaoz::vulkan
