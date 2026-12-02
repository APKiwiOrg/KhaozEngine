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
static_assert(last_format < 32);

} // namespace

void device::probe_attachment_formats() {
    const auto dimension = [&](VkFormat format, uint32_t usage) {
        if (format == VK_FORMAT_UNDEFINED)
            return 0u;
        VkImageFormatProperties properties{};
        const auto result = instance_api_.vkGetPhysicalDeviceImageFormatProperties(
            physical.handle, format, VK_IMAGE_TYPE_2D, VK_IMAGE_TILING_OPTIMAL, texture_image_usage(usage), 0,
            &properties);
        if (result == VK_ERROR_FORMAT_NOT_SUPPORTED)
            return 0u;
        check(result, {"vkGetPhysicalDeviceImageFormatProperties", "Could not query attachment format support"});
        if ((properties.sampleCounts & abi_u32(VK_SAMPLE_COUNT_1_BIT)) == 0)
            return 0u;
        const auto& limits = physical.properties.limits;
        return std::min({properties.maxExtent.width, properties.maxExtent.height, limits.maxFramebufferWidth,
                         limits.maxFramebufferHeight});
    };

    for (uint32_t format = 0; format <= last_format; ++format) {
        const auto bit = 1u << format;
        const auto color = find_color_format(format).format;
        const auto depth = find_depth_format(format);
        if (dimension(color, color_usage) != 0)
            color_attachment_formats_ |= bit;
        if (const auto size = dimension(color, color_usage | sampled_usage); size != 0) {
            sampled_color_attachment_formats_ |= bit;
            max_render_texture_dimension_ =
                max_render_texture_dimension_ == 0 ? size : std::min(max_render_texture_dimension_, size);
        }
        if (dimension(depth, depth_usage) != 0)
            depth_attachment_formats_ |= bit;
        if (dimension(depth, depth_usage | sampled_usage) != 0)
            sampled_depth_attachment_formats_ |= bit;
    }
}

bool device::supports_attachment_format(const khaoz_gpu_texture_desc& request) const noexcept {
    if (request.format > last_format)
        return false;
    const bool sampled = sampled_texture(request.usage);
    const auto mask = (request.usage & depth_usage) != 0
                          ? (sampled ? sampled_depth_attachment_formats_ : depth_attachment_formats_)
                          : (sampled ? sampled_color_attachment_formats_ : color_attachment_formats_);
    return (mask & (1u << request.format)) != 0;
}

} // namespace khaoz::vulkan
