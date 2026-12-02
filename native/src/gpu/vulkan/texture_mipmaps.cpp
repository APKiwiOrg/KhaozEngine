#include "dispatch.hpp"
#include "texture.hpp"

namespace khaoz::vulkan {
namespace {

using gpu::abi_u32;
VkOffset3D blit_end(VkExtent2D extent) {
    return {static_cast<int32_t>(extent.width), static_cast<int32_t>(extent.height), 1};
}

} // namespace

bool device::supports_linear_blit(VkFormat format) const {
    VkFormatProperties features{};
    instance_api_.vkGetPhysicalDeviceFormatProperties(physical.handle, format, &features);
    constexpr auto required = abi_u32(VK_FORMAT_FEATURE_BLIT_SRC_BIT) | abi_u32(VK_FORMAT_FEATURE_BLIT_DST_BIT) |
                              abi_u32(VK_FORMAT_FEATURE_SAMPLED_IMAGE_FILTER_LINEAR_BIT);
    return (features.optimalTilingFeatures & required) == required;
}

void recording::generate_mipmaps(const std::shared_ptr<texture>& target) {
    retain(target);
    finish_rendering();
    constexpr auto read = VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL;
    constexpr auto write = VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL;
    for (uint32_t level = 1; level < target->desc.mip_levels; ++level) {
        const auto previous = level - 1;
        transition_texture(*target, target->subresource_range({previous, 0}, target->layers), {read});
        transition_texture(*target, target->subresource_range({level, 0}, target->layers), {write, true});

        VkImageBlit blit{};
        blit.srcSubresource = target->subresource({previous, 0}, target->layers);
        blit.srcOffsets[1] = blit_end(target->extent(previous));
        blit.dstSubresource = target->subresource({level, 0}, target->layers);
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
    return with_device(owner, refusal, [&](auto& device, auto& lock) {
        auto target = gpu::registry().get<texture>(owner, target_id, KHAOZ_GPU_KIND_TEXTURE);
        if (target->desc.mip_levels <= 1 || target->handle == VK_NULL_HANDLE) {
            khaoz_gpu_refusal details{};
            details.reason = gpu::abi_u32(KHAOZ_GPU_REASON_MIP_CHAIN_REQUIRED);
            details.subject = target_id;
            details.invalid_value = target->desc.mip_levels;
            details.required_usage = target->staging != nullptr ? gpu::abi_u32(KHAOZ_GPU_TEXTURE_STAGING) : 0u;
            details.binding = target->handle == VK_NULL_HANDLE ? 1u : 0u;
            throw gpu::refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details,
                                     "Mip generation requires an image with more than one mip level"};
        }
        const command_list_lock serial(device, lock, {owner, commands});
        auto work = require_recording(owner, commands);
        if (!target->can_generate_mipmaps()) {
            gpu::refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_UNSUPPORTED,
                        "Mip generation requires a single-sample color texture with linear blit support", target_id);
        }
        device.while_unlocked(lock, [&] {
            const auto active = std::move(work);
            const auto image = std::move(target);
            active->generate_mipmaps(image);
        });
    });
}
