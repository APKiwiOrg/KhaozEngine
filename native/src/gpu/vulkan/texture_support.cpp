#include "texture_support.hpp"

#include <array>

namespace khaoz::vulkan {
namespace {

using gpu::abi_u32;

constexpr auto sampled = abi_u32(KHAOZ_GPU_TEXTURE_SAMPLED);
constexpr auto storage = abi_u32(KHAOZ_GPU_TEXTURE_STORAGE);
constexpr auto color = abi_u32(KHAOZ_GPU_TEXTURE_RENDER_TARGET);
constexpr auto depth = abi_u32(KHAOZ_GPU_TEXTURE_DEPTH_STENCIL);
constexpr std::array profiles{0u,    sampled,         storage,         sampled | storage,
                              color, color | sampled, color | storage, color | sampled | storage};
constexpr std::array image_flags{VkImageCreateFlags{0}, abi_u32(VK_IMAGE_CREATE_CUBE_COMPATIBLE_BIT)};
constexpr auto blit_features = abi_u32(VK_FORMAT_FEATURE_BLIT_SRC_BIT) | abi_u32(VK_FORMAT_FEATURE_BLIT_DST_BIT) |
                               abi_u32(VK_FORMAT_FEATURE_SAMPLED_IMAGE_FILTER_LINEAR_BIT);

} // namespace

void texture_support::probe(const VolkInstanceTable& api, VkPhysicalDevice physical) {
    const auto probe_format = [&](VkFormat format, bool depth_format) {
        if (format == VK_FORMAT_UNDEFINED)
            return;
        VkFormatProperties features{};
        api.vkGetPhysicalDeviceFormatProperties(physical, format, &features);
        linear_blits_.emplace(format, (features.optimalTilingFeatures & blit_features) == blit_features);

        for (const auto optional : profiles) {
            if (depth_format && (optional & color) != 0)
                continue;
            const auto usage = texture_image_usage(optional | (depth_format ? depth : 0u));
            for (const auto flags : image_flags) {
                VkImageFormatProperties limits{};
                const auto status = api.vkGetPhysicalDeviceImageFormatProperties(
                    physical, format, VK_IMAGE_TYPE_2D, VK_IMAGE_TILING_OPTIMAL, usage, flags, &limits);
                images_.emplace(image_profile{format, usage, flags}, image_limits{status, limits});
            }
        }
    };

    for (uint32_t pixel = 0; pixel <= abi_u32(KHAOZ_GPU_FORMAT_RGBA32_FLOAT); ++pixel) {
        probe_format(find_color_format(pixel).format, false);
        probe_format(find_depth_format(pixel), true);
    }
}

VkImageFormatProperties texture_support::properties(image_profile profile) const {
    const auto match = images_.find(profile);
    if (match == images_.end() || match->second.status == VK_ERROR_FORMAT_NOT_SUPPORTED)
        return {};
    check(match->second.status, {"vkGetPhysicalDeviceImageFormatProperties", "Could not query texture format support"});
    return match->second.properties;
}

VkImageFormatProperties texture_support::attachment_properties(VkFormat format, uint32_t usage) const {
    return properties({format, texture_image_usage(usage), 0});
}

bool texture_support::admits(const VkImageCreateInfo& image) const {
    const auto limits = properties({image.format, image.usage, image.flags});
    return image.extent.width <= limits.maxExtent.width && image.extent.height <= limits.maxExtent.height &&
           image.mipLevels <= limits.maxMipLevels && image.arrayLayers <= limits.maxArrayLayers &&
           (limits.sampleCounts & image.samples) != 0;
}

bool texture_support::supports_linear_blit(VkFormat format) const {
    const auto match = linear_blits_.find(format);
    return match != linear_blits_.end() && match->second;
}

} // namespace khaoz::vulkan
