#include "dispatch.hpp"
#include "texture.hpp"

namespace khaoz::vulkan {
namespace {

using namespace gpu;

resolve_texture shape(const texture& image) {
    const auto& desc = image.desc;
    return {desc.width, desc.height, desc.format, desc.usage, desc.sample_count};
}

std::shared_ptr<texture> resolve_image(gpu::resolve_recording recording, khaoz_gpu_handle target) {
    return registry().get<texture>(recording.owner, target, KHAOZ_GPU_KIND_TEXTURE);
}

} // namespace

gpu::resolve_textures device::inspect_resolve(gpu::resolve_recording target,
                                              const khaoz_gpu_texture_resolve_desc& request) {
    std::lock_guard lock(mutex);
    require_operational();
    const auto list = commands_for(target.owner, target.commands);
    return {shape(*resolve_image(target, request.source)), shape(*resolve_image(target, request.destination)),
            list->active != nullptr && !list->sealed};
}

void device::resolve(gpu::resolve_recording target, const khaoz_gpu_texture_resolve_desc& request) {
    const deliver_validation_on_exit delivery{*this};
    std::unique_lock lock(mutex);
    require_operational();
    const command_list_lock serial(*this, lock, {target.owner, target.commands});
    auto work = require_live_recording(*this, {target.owner, target.commands});
    while_unlocked(lock, [&] {
        const auto active = std::move(work);
        const auto source = resolve_image(target, request.source);
        const auto destination = resolve_image(target, request.destination);
        active->resolve_texture(source, destination);
    });
}

void recording::resolve_texture(const std::shared_ptr<texture>& source, const std::shared_ptr<texture>& target) {
    retain(source);
    retain(target);
    finish_rendering();
    constexpr auto read = VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL;
    constexpr auto write = VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL;
    constexpr VkImageSubresourceRange range{VK_IMAGE_ASPECT_COLOR_BIT, 0, 1, 0, 1};
    transition_texture(*source, range, {read});
    transition_texture(*target, range, {write, true});

    const auto extent = source->extent(0);
    const VkImageResolve region{
        source->subresource({}), {}, target->subresource({}), {}, {extent.width, extent.height, 1}};
    owner_.api.vkCmdResolveImage(commands, source->handle, read, target->handle, write, 1, &region);
}

} // namespace khaoz::vulkan
