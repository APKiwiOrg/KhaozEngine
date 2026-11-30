#include "dispatch.hpp"
#include "pixel_format.hpp"
#include "texture.hpp"

#include <algorithm>
#include <bit>
#include <limits>

namespace khaoz::vulkan {
namespace {

using gpu::abi_u32;
constexpr auto mip_usage = abi_u32(KHAOZ_GPU_TEXTURE_SAMPLED) | abi_u32(KHAOZ_GPU_TEXTURE_GENERATE_MIPMAPS);
constexpr VkFormat format = VK_FORMAT_R8G8B8A8_UNORM;

VkOffset3D blit_end(VkExtent2D extent) {
    return {static_cast<int32_t>(extent.width), static_cast<int32_t>(extent.height), 1};
}

} // namespace

bool device::probe_mipmap_generation() const {
    VkFormatProperties features{};
    instance_api_.vkGetPhysicalDeviceFormatProperties(physical.handle, format, &features);
    constexpr auto required = abi_u32(VK_FORMAT_FEATURE_BLIT_SRC_BIT) | abi_u32(VK_FORMAT_FEATURE_BLIT_DST_BIT) |
                              abi_u32(VK_FORMAT_FEATURE_SAMPLED_IMAGE_FILTER_LINEAR_BIT);
    if ((features.optimalTilingFeatures & required) != required)
        return false;
    VkImageFormatProperties properties{};
    const auto status = instance_api_.vkGetPhysicalDeviceImageFormatProperties(
        physical.handle, format, VK_IMAGE_TYPE_2D, VK_IMAGE_TILING_OPTIMAL, texture_image_usage(mip_usage), 0,
        &properties);
    if (status == VK_ERROR_FORMAT_NOT_SUPPORTED)
        return false;
    check(status, "Could not query mip generation format support");
    return (properties.sampleCounts & abi_u32(VK_SAMPLE_COUNT_1_BIT)) != 0 && properties.maxMipLevels > 1 &&
           std::max(properties.maxExtent.width, properties.maxExtent.height) > 1;
}

bool device::supports_mipmap_generation(const khaoz_gpu_texture_desc& request) const noexcept {
    const auto longest = std::max(request.width, request.height);
    return rgba8_linear_mipmaps_ && request.format == abi_u32(KHAOZ_GPU_FORMAT_RGBA8_UNORM) &&
           request.usage == mip_usage && request.array_layers == 1 && request.is_array == 0 &&
           request.sample_count == 1 && request.mip_levels > 1 &&
           request.mip_levels == static_cast<uint32_t>(std::bit_width(longest)) &&
           longest <= static_cast<uint32_t>(std::numeric_limits<int32_t>::max());
}

void recording::generate_mipmaps(const std::shared_ptr<texture>& target) {
    retain(target);
    finish_rendering();
    constexpr auto read = VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL;
    constexpr auto write = VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL;
    for (uint32_t level = 1; level < target->desc.mip_levels; ++level) {
        const auto previous = level - 1;
        transition_texture(*target, {target->aspects, previous, 1, 0, 1}, {read});
        transition_texture(*target, {target->aspects, level, 1, 0, 1}, {write, true});

        VkImageBlit blit{};
        blit.srcSubresource = target->subresource({previous, 0});
        blit.srcOffsets[1] = blit_end(target->extent(previous));
        blit.dstSubresource = target->subresource({level, 0});
        blit.dstOffsets[1] = blit_end(target->extent(level));
        owner_.api.vkCmdBlitImage(commands, target->handle, read, target->handle, write, 1, &blit, VK_FILTER_LINEAR);
    }
}

} // namespace khaoz::vulkan

// The ABI checks the fixed-width handles against their kinds and owner.
// NOLINTBEGIN(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_gpu_commands_generate_mipmaps(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                            khaoz_gpu_handle target_id, khaoz_gpu_refusal* refusal) {
    // NOLINTEND(bugprone-easily-swappable-parameters)
    using namespace khaoz;
    using namespace khaoz::vulkan;
    return with_device(owner, refusal, [&](auto& device, auto&) {
        const auto target = gpu::registry().get<texture>(owner, target_id, KHAOZ_GPU_KIND_TEXTURE);
        if (target->desc.mip_levels <= 1 || target->staging != nullptr || target->handle == VK_NULL_HANDLE) {
            khaoz_gpu_refusal details{};
            details.reason = gpu::abi_u32(KHAOZ_GPU_REASON_MIP_CHAIN_REQUIRED);
            details.subject = target_id;
            details.invalid_value = target->desc.mip_levels;
            details.required_usage = target->staging != nullptr ? gpu::abi_u32(KHAOZ_GPU_TEXTURE_STAGING) : 0u;
            details.binding = target->handle == VK_NULL_HANDLE ? 1u : 0u;
            throw gpu::refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details,
                                     "Mip generation requires an image with more than one mip level"};
        }
        const auto work = require_recording(owner, commands);
        if (!device.supports_mipmap_generation(target->desc)) {
            gpu::refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_UNSUPPORTED,
                        "Mip generation requires the supported sampled mip profile", target_id);
        }
        work->generate_mipmaps(target);
    });
}
