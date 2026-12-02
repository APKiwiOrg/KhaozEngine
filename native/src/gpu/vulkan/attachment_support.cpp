#include "device.hpp"
#include "pixel_format.hpp"

#include <algorithm>

namespace khaoz::vulkan {
namespace {

using gpu::abi_u32;

constexpr auto color_usage = abi_u32(KHAOZ_GPU_TEXTURE_RENDER_TARGET);
constexpr auto depth_usage = abi_u32(KHAOZ_GPU_TEXTURE_DEPTH_STENCIL);
constexpr auto sampled_usage = abi_u32(KHAOZ_GPU_TEXTURE_SAMPLED);
constexpr auto last_format = abi_u32(KHAOZ_GPU_FORMAT_RGBA32_FLOAT);
constexpr VkSampleCountFlags supported_samples = abi_u32(VK_SAMPLE_COUNT_1_BIT) | abi_u32(VK_SAMPLE_COUNT_2_BIT) |
                                                 abi_u32(VK_SAMPLE_COUNT_4_BIT) | abi_u32(VK_SAMPLE_COUNT_8_BIT) |
                                                 abi_u32(VK_SAMPLE_COUNT_16_BIT) | abi_u32(VK_SAMPLE_COUNT_32_BIT);
static_assert(last_format < 32);

} // namespace

void device::probe_attachment_formats() {
    const auto query = [&](VkFormat format, uint32_t usage) {
        VkImageFormatProperties properties{};
        if (format == VK_FORMAT_UNDEFINED)
            return properties;
        const auto result = instance_api_.vkGetPhysicalDeviceImageFormatProperties(
            physical.handle, format, VK_IMAGE_TYPE_2D, VK_IMAGE_TILING_OPTIMAL, texture_image_usage(usage), 0,
            &properties);
        if (result == VK_ERROR_FORMAT_NOT_SUPPORTED)
            return VkImageFormatProperties{};
        check(result, {"vkGetPhysicalDeviceImageFormatProperties", "Could not query attachment format support"});
        return properties;
    };

    const auto& limits = physical.properties.limits;
    for (uint32_t format = 0; format <= last_format; ++format) {
        const auto bit = 1u << format;
        const auto color = find_color_format(format).format;
        const auto depth = find_depth_format(format);
        const auto sampled_color = query(color, color_usage | sampled_usage);
        const auto depth_limit = (depth_aspects(depth) & VK_IMAGE_ASPECT_STENCIL_BIT) != 0
                                     ? limits.framebufferDepthSampleCounts & limits.framebufferStencilSampleCounts
                                     : limits.framebufferDepthSampleCounts;
        auto& masks = attachment_samples_[format];
        masks.color = query(color, color_usage).sampleCounts & limits.framebufferColorSampleCounts & supported_samples;
        masks.sampled_color = sampled_color.sampleCounts & limits.framebufferColorSampleCounts & supported_samples;
        masks.depth = query(depth, depth_usage).sampleCounts & depth_limit & supported_samples;
        masks.sampled_depth = query(depth, depth_usage | sampled_usage).sampleCounts & depth_limit & supported_samples;

        if ((masks.color & VK_SAMPLE_COUNT_1_BIT) != 0)
            color_attachment_formats_ |= bit;
        if ((masks.sampled_color & VK_SAMPLE_COUNT_1_BIT) != 0) {
            sampled_color_attachment_formats_ |= bit;
            const auto size = std::min({sampled_color.maxExtent.width, sampled_color.maxExtent.height,
                                        limits.maxFramebufferWidth, limits.maxFramebufferHeight});
            max_render_texture_dimension_ =
                max_render_texture_dimension_ == 0 ? size : std::min(max_render_texture_dimension_, size);
        }
        if ((masks.depth & VK_SAMPLE_COUNT_1_BIT) != 0)
            depth_attachment_formats_ |= bit;
        if ((masks.sampled_depth & VK_SAMPLE_COUNT_1_BIT) != 0)
            sampled_depth_attachment_formats_ |= bit;
    }

    sample_count_mask_ =
        VK_SAMPLE_COUNT_1_BIT | (attachment_samples_[abi_u32(KHAOZ_GPU_FORMAT_RGBA8_UNORM)].sampled_color &
                                 attachment_samples_[abi_u32(KHAOZ_GPU_FORMAT_R32_FLOAT)].sampled_color &
                                 attachment_samples_[abi_u32(KHAOZ_GPU_FORMAT_D32_FLOAT_S8_UINT)].sampled_depth);
}

bool device::supports_attachment_format(const khaoz_gpu_texture_desc& request) const noexcept {
    if (request.format > last_format)
        return false;
    const bool sampled = sampled_texture(request.usage);
    const auto& masks = attachment_samples_[request.format];
    const auto mask = (request.usage & depth_usage) != 0 ? (sampled ? masks.sampled_depth : masks.depth)
                                                         : (sampled ? masks.sampled_color : masks.color);
    return (mask & request.sample_count) != 0;
}

} // namespace khaoz::vulkan
