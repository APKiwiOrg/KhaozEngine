#include "device.hpp"
#include "texture.hpp"

#include <algorithm>
#include <utility>

namespace khaoz::vulkan {
namespace {

using namespace khaoz::gpu;

void require_framebuffer(const rendering_state& state) {
    if (state.target == nullptr)
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_FRAMEBUFFER_NOT_BOUND,
               "The command requires a framebuffer");
}

VkRenderingAttachmentInfo attachment(const texture& image, VkImageLayout layout, bool clear, bool discard) {
    auto info = khaoz::vulkan::info<VkRenderingAttachmentInfo>(VK_STRUCTURE_TYPE_RENDERING_ATTACHMENT_INFO);
    info.imageView = image.attachment_view;
    info.imageLayout = layout;
    info.loadOp = clear ? VK_ATTACHMENT_LOAD_OP_CLEAR : VK_ATTACHMENT_LOAD_OP_LOAD;
    info.storeOp = discard ? VK_ATTACHMENT_STORE_OP_DONT_CARE : VK_ATTACHMENT_STORE_OP_STORE;
    return info;
}

} // namespace

void recording::set_framebuffer(const std::shared_ptr<const framebuffer>& target, attachment_stores stores) {
    if (rendering_.target == target && rendering_.stores == stores)
        return;
    rendering_state next{target, stores, std::vector<std::optional<VkClearColorValue>>(target->colors.size()), {}};
    retain(target);
    finish_rendering();
    rendering_ = std::move(next);
}

void recording::clear_color(const khaoz_gpu_color_clear_desc& clear) {
    require_framebuffer(rendering_);
    if (clear.index >= rendering_.colors.size()) {
        khaoz_gpu_refusal details{};
        details.reason = abi_u32(KHAOZ_GPU_REASON_COLOR_ATTACHMENT_INDEX);
        details.invalid_value = clear.index;
        throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "The color attachment index is out of range"};
    }
    rendering_.colors[clear.index] = VkClearColorValue{.float32 = {clear.red, clear.green, clear.blue, clear.alpha}};
}

void recording::clear_depth(float depth) {
    require_framebuffer(rendering_);
    if (rendering_.target->depth == nullptr)
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_DEPTH_ATTACHMENT_MISSING,
               "The framebuffer has no depth attachment");
    if (!(depth >= 0 && depth <= 1))
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_RANGE, "The clear depth is out of range");
    rendering_.depth = depth;
}

void recording::finish_rendering() {
    if (!rendering_.depth &&
        std::ranges::none_of(rendering_.colors, [](const auto& clear) { return clear.has_value(); }))
        return;

    const auto& target = *rendering_.target;
    std::vector<VkRenderingAttachmentInfo> colors;
    colors.reserve(target.colors.size());
    for (size_t index = 0; index < target.colors.size(); ++index) {
        const auto& image = *target.colors[index];
        const auto& clear = rendering_.colors[index];
        const auto layout = VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL;
        transition_texture(image, {image.aspects, 0, 1, 0, 1}, {layout, true});
        const bool discard = (rendering_.stores.discard_color_mask & (uint64_t{1} << index)) != 0;
        auto info = attachment(image, layout, clear.has_value(), discard);
        if (clear)
            info.clearValue.color = *clear;
        colors.push_back(info);
    }

    auto render = info<VkRenderingInfo>(VK_STRUCTURE_TYPE_RENDERING_INFO);
    render.renderArea.extent = target.extent;
    render.layerCount = 1;
    render.colorAttachmentCount = static_cast<uint32_t>(colors.size());
    render.pColorAttachments = colors.data();

    VkRenderingAttachmentInfo depth{};
    VkRenderingAttachmentInfo stencil{};
    if (target.depth != nullptr) {
        const auto& image = *target.depth;
        const auto layout = VK_IMAGE_LAYOUT_DEPTH_STENCIL_ATTACHMENT_OPTIMAL;
        transition_texture(image, {image.aspects, 0, 1, 0, 1}, {layout, true});
        depth = attachment(image, layout, rendering_.depth.has_value(), rendering_.stores.discard_depth);
        depth.clearValue.depthStencil = {rendering_.depth.value_or(0), 0};
        render.pDepthAttachment = &depth;
        if ((image.aspects & abi_u32(VK_IMAGE_ASPECT_STENCIL_BIT)) != 0) {
            stencil = depth;
            stencil.storeOp =
                rendering_.stores.discard_stencil ? VK_ATTACHMENT_STORE_OP_DONT_CARE : VK_ATTACHMENT_STORE_OP_STORE;
            render.pStencilAttachment = &stencil;
        }
    }

    owner_.api.vkCmdBeginRendering(commands, &render);
    owner_.api.vkCmdEndRendering(commands);
    for (auto& clear : rendering_.colors)
        clear.reset();
    rendering_.depth.reset();
}

} // namespace khaoz::vulkan
