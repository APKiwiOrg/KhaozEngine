#include "gpu/legacy_vulkan.hpp"
#include "texture_mipmap_admission.hpp"

namespace khaoz::vulkan {
namespace {

VkOffset3D blit_end(VkExtent2D extent) {
    return {static_cast<int32_t>(extent.width), static_cast<int32_t>(extent.height), 1};
}

} // namespace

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
khaoz_status khaoz::vulkan::legacy::commands_generate_mipmaps(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                              khaoz_gpu_handle target_id, khaoz_gpu_refusal* refusal) {
    // NOLINTEND(bugprone-easily-swappable-parameters)
    using namespace khaoz;
    using namespace khaoz::vulkan;
    return with_device(owner, refusal, [&](auto& device, auto& lock) {
        record_mipmaps(device, lock, {owner, commands, target_id},
                       [&] { return command_list_lock(device, lock, {owner, commands}); });
    });
}
