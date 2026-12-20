#include "device.hpp"
#include "swapchain_generation.hpp"
#include "texture.hpp"

#include <algorithm>
#include <limits>
#include <utility>

namespace khaoz::vulkan {
namespace {

using namespace khaoz::gpu;

VkRenderingAttachmentInfo attachment(VkImageView view, VkImageLayout layout, bool clear, bool discard) {
    auto info = khaoz::vulkan::info<VkRenderingAttachmentInfo>(VK_STRUCTURE_TYPE_RENDERING_ATTACHMENT_INFO);
    info.imageView = view;
    info.imageLayout = layout;
    info.loadOp = clear ? VK_ATTACHMENT_LOAD_OP_CLEAR : VK_ATTACHMENT_LOAD_OP_LOAD;
    info.storeOp = discard ? VK_ATTACHMENT_STORE_OP_DONT_CARE : VK_ATTACHMENT_STORE_OP_STORE;
    return info;
}

} // namespace

uint32_t framebuffer::color_format(size_t index) const noexcept {
    return presentation != nullptr ? presentation->generation->format : colors[index]->desc.format;
}

uint32_t framebuffer::depth_format() const noexcept { return depth != nullptr ? depth->desc.format : UINT32_MAX; }

const framebuffer& recording::require_framebuffer() const {
    if (rendering_.target == nullptr)
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_FRAMEBUFFER_NOT_BOUND,
               "The command requires a framebuffer");
    return *rendering_.target;
}

void recording::set_framebuffer(const std::shared_ptr<const framebuffer>& target, attachment_stores stores) {
    if (rendering_.target == target && rendering_.stores == stores)
        return;
    rendering_state next{
        .target = target,
        .stores = stores,
        .colors = std::vector<std::optional<VkClearColorValue>>(target->color_count()),
        .depth = {},
        .scissor = {{}, target->extent},
        .viewport_dirty = true,
        .scissor_dirty = true,
    };
    retain(target);
    finish_rendering();
    if (target->presentation != nullptr)
        bound_frame_ = target->presentation;
    rendering_ = std::move(next);
}

void recording::clear_active_attachment(const VkClearAttachment& clear, VkExtent2D extent) {
    const VkClearRect rect{{{}, extent}, 0, 1};
    owner_.api.vkCmdClearAttachments(commands, 1, &clear, 1, &rect);
    // MoltenVK clears can replace descriptor state. https://github.com/KhronosGroup/MoltenVK/issues/2872
    if (owner_.physical.moltenvk) {
        for (auto& binding : draw_.sets)
            binding.dirty = true;
    }
}

void recording::clear_color(const khaoz_gpu_color_clear_desc& clear) {
    const auto& target = require_framebuffer();
    if (clear.index >= rendering_.colors.size()) {
        khaoz_gpu_refusal details{};
        details.reason = abi_u32(KHAOZ_GPU_REASON_COLOR_ATTACHMENT_INDEX);
        details.invalid_value = clear.index;
        throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "The color attachment index is out of range"};
    }
    const VkClearColorValue value{.float32 = {clear.red, clear.green, clear.blue, clear.alpha}};
    if (rendering_.active) {
        clear_active_attachment({abi_u32(VK_IMAGE_ASPECT_COLOR_BIT), clear.index, {.color = value}}, target.extent);
    } else {
        rendering_.colors[clear.index] = value;
    }
}

void recording::clear_depth(float depth) {
    const auto& target = require_framebuffer();
    if (target.depth == nullptr)
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_DEPTH_ATTACHMENT_MISSING,
               "The framebuffer has no depth attachment");
    if (!(depth >= 0 && depth <= 1))
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_RANGE, "The clear depth is out of range");
    if (rendering_.active) {
        clear_active_attachment({target.depth->aspects, 0, {.depthStencil = {depth, 0}}}, target.extent);
    } else {
        rendering_.depth = depth;
    }
}

void recording::set_scissor(const khaoz_gpu_scissor_desc& scissor) {
    if (scissor.index != 0) {
        khaoz_gpu_refusal details{};
        details.reason = abi_u32(KHAOZ_GPU_REASON_SCISSOR_INDEX);
        details.invalid_value = scissor.index;
        throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "The scissor index must be zero"};
    }
    constexpr auto limit = static_cast<uint64_t>(std::numeric_limits<int32_t>::max());
    if (uint64_t{scissor.x} + scissor.width > limit || uint64_t{scissor.y} + scissor.height > limit)
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_SCISSOR_COORDINATE,
               "The scissor exceeds the signed coordinate range");
    rendering_.scissor = {{static_cast<int32_t>(scissor.x), static_cast<int32_t>(scissor.y)},
                          {scissor.width, scissor.height}};
    rendering_.scissor_dirty = true;
}

void recording::set_full_scissor() {
    rendering_.scissor = {{}, require_framebuffer().extent};
    rendering_.scissor_dirty = true;
}

void recording::prepare_rendering() {
    if (!rendering_.active)
        begin_rendering();
    if (rendering_.viewport_dirty) {
        const auto extent = rendering_.target->extent;
        const auto height = static_cast<float>(extent.height);
        const VkViewport viewport{0, height, static_cast<float>(extent.width), -height, 0, 1};
        owner_.api.vkCmdSetViewport(commands, 0, 1, &viewport);
        rendering_.viewport_dirty = false;
    }
    if (rendering_.scissor_dirty) {
        owner_.api.vkCmdSetScissor(commands, 0, 1, &rendering_.scissor);
        rendering_.scissor_dirty = false;
    }
}

void recording::finish_rendering() {
    if (!rendering_.active && (rendering_.depth || std::ranges::any_of(rendering_.colors, [](const auto& clear) {
                                   return clear.has_value();
                               })))
        begin_rendering();
    if (rendering_.active) {
        owner_.api.vkCmdEndRendering(commands);
        rendering_.active = false;
    }
}

void recording::begin_rendering() {
    const auto& target = *rendering_.target;
    std::vector<VkRenderingAttachmentInfo> colors;
    colors.reserve(target.color_count());
    for (size_t index = 0; index < target.color_count(); ++index) {
        const auto& clear = rendering_.colors[index];
        const auto layout = VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL;
        VkImageView view{};
        if (const auto& frame = target.presentation) {
            const auto& image = frame->generation->images[frame->image_index];
            layouts_.transition(commands, {image.image, swapchain_color_range, VK_IMAGE_LAYOUT_PRESENT_SRC_KHR},
                                {layout, true});
            view = image.view;
            writes_presentation_ = true;
        } else {
            const auto& image = *target.colors[index];
            transition_texture(image, {image.aspects, 0, 1, 0, 1}, {layout, true});
            view = image.attachment_view;
        }
        const bool discard = (rendering_.stores.discard_color_mask & (uint64_t{1} << index)) != 0;
        auto info = attachment(view, layout, clear.has_value(), discard);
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
        depth =
            attachment(image.attachment_view, layout, rendering_.depth.has_value(), rendering_.stores.discard_depth);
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
    rendering_.active = true;
    for (auto& clear : rendering_.colors)
        clear.reset();
    rendering_.depth.reset();
}

} // namespace khaoz::vulkan
