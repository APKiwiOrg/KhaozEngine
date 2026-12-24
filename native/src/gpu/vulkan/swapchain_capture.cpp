#include "dispatch.hpp"
#include "gpu/legacy_vulkan.hpp"
#include "swapchain_generation.hpp"
#include "texture.hpp"

namespace khaoz::vulkan {
namespace {

void require_copy_shape(const framebuffer& frame, const texture& target, khaoz_gpu_handle id) {
    const auto& desc = target.desc;
    const auto format = frame.color_format(0);
    if (desc.width == frame.extent.width && desc.height == frame.extent.height && desc.format == format &&
        desc.mip_levels == 1 && desc.sample_count == 1)
        return;

    khaoz_gpu_refusal details{};
    details.reason = KHAOZ_GPU_REASON_SWAPCHAIN_COPY_SHAPE;
    details.subject = id;
    details.limit = frame.extent.width;
    details.invalid_value = frame.extent.height;
    details.actual_kind = format;
    throw gpu::refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "The destination must match the swapchain image"};
}

} // namespace

bool window_frames::copyable() const noexcept {
    return drawable() && current->presentation->generation->capture_enabled;
}

const framebuffer& device::require_copyable_frame() const {
    if (!window_frames_.copyable())
        gpu::refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_SWAPCHAIN_NOT_COPYABLE,
                    "There is no copyable swapchain image");
    return *window_frames_.current;
}

void recording::copy_swapchain_color(const std::shared_ptr<texture>& target) {
    retain_texture(target);
    finish_rendering();
    const auto& frame = *bound_frame_;
    const auto& chain = *frame.generation;
    const auto image = chain.images[frame.image_index].image;
    layouts_.transition(commands, {image, swapchain_color_range, VK_IMAGE_LAYOUT_PRESENT_SRC_KHR},
                        {VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL});
    constexpr VkImageSubresourceLayers color{VK_IMAGE_ASPECT_COLOR_BIT, 0, 0, 1};
    copy_image_to_texture(image, color, *target, {}, chain.extent);
    writes_presentation_ = true;
}

} // namespace khaoz::vulkan

// The ABI validates the kinds and owner of the fixed-width handles.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status khaoz::vulkan::legacy::commands_copy_swapchain_color(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                                  khaoz_gpu_handle destination,
                                                                  khaoz_gpu_refusal* refusal) {
    using namespace khaoz::gpu;
    using namespace khaoz::vulkan;
    return with_work(owner, refusal, [&](auto& device, auto& lock) {
        if (device.is_lost())
            static_cast<void>(require_live_recording(device, {owner, commands}));
        static_cast<void>(device.require_copyable_frame());
        const command_list_lock serial(device, lock, {owner, commands});
        const auto& frame = device.require_copyable_frame();
        auto target = registry().get<texture>(owner, destination, KHAOZ_GPU_KIND_TEXTURE);
        require_copy_shape(frame, *target, destination);
        auto work = require_live_recording(device, {owner, commands});
        if (work->bound_frame() != frame.presentation)
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_SWAPCHAIN_NOT_BOUND,
                   "The recording must bind the currently acquired image", commands);
        if (target->staging != nullptr)
            require_unmapped(*target->staging, destination);
        device.while_unlocked(lock, [&] {
            const auto active = std::move(work);
            const auto image = std::move(target);
            active->copy_swapchain_color(image);
        });
    });
}
