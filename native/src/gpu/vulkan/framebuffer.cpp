#include "dispatch.hpp"
#include "gpu/legacy_vulkan.hpp"
#include "texture.hpp"

#include <algorithm>
#include <limits>

namespace {

using namespace khaoz::gpu;
using namespace khaoz::vulkan;

[[noreturn]] void refuse_attachment(khaoz_gpu_reason reason, khaoz_gpu_refusal details, const char* message) {
    details.reason = abi_u32(reason);
    throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, message};
}

struct attachment_ref {
    khaoz_gpu_handle id;
    uint32_t index;
    uint32_t usage;
};

std::shared_ptr<const texture> require_attachment(khaoz_gpu_handle owner, framebuffer& result,
                                                  attachment_ref attachment) {
    const auto image = registry().get<texture>(owner, attachment.id, KHAOZ_GPU_KIND_TEXTURE);
    if (result.extent.width == 0) {
        result.extent = image->extent(0);
        result.sample_count = image->desc.sample_count;
    }
    khaoz_gpu_refusal details{};
    details.subject = attachment.id;
    details.binding = attachment.index;
    if (image->desc.width != result.extent.width || image->desc.height != result.extent.height ||
        image->desc.sample_count != result.sample_count) {
        refuse_attachment(KHAOZ_GPU_REASON_FRAMEBUFFER_SHAPE, details,
                          "Framebuffer attachments must share a size and sample count");
    }
    if (image->attachment_view == VK_NULL_HANDLE || (image->desc.usage & attachment.usage) == 0) {
        details.invalid_value = image->desc.usage;
        details.required_usage = attachment.usage;
        refuse_attachment(KHAOZ_GPU_REASON_FRAMEBUFFER_VIEW, details,
                          "The texture has no view for the requested attachment role");
    }
    if (std::ranges::find(result.colors, image) != result.colors.end())
        refuse_attachment(KHAOZ_GPU_REASON_FRAMEBUFFER_DUPLICATE_ATTACHMENT, details,
                          "A framebuffer cannot list the same color attachment twice");
    return image;
}

} // namespace

khaoz_gpu_framebuffer_info khaoz::vulkan::device::describe_framebuffer(framebuffer_query query) {
    const std::lock_guard state(mutex);
    require_operational();
    const auto target = registry().get<const framebuffer>(query.owner, query.framebuffer, KHAOZ_GPU_KIND_FRAMEBUFFER);
    khaoz_gpu_framebuffer_info info{};
    info.size = sizeof(info);
    info.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    if (owns_presentation_framebuffer(query.framebuffer)) {
        info.color_count = 1;
        info.color_formats[0] = require_window_format();
        info.depth_format = UINT32_MAX;
        info.sample_count = window_sample_count;
        return info;
    }
    info.color_count = static_cast<uint32_t>(target->color_count());
    for (uint32_t index = 0; index < info.color_count; ++index)
        info.color_formats[index] = target->color_format(index);
    info.depth_format = target->depth_format();
    info.sample_count = target->sample_count;
    return info;
}

khaoz_status khaoz::vulkan::legacy::framebuffer_create(khaoz_gpu_handle owner, const khaoz_gpu_framebuffer_desc* desc,
                                                       khaoz_gpu_handle* id, khaoz_gpu_refusal* refusal) {
    return with_device(owner, refusal, [&](auto& device, auto& lock) {
        output(id) = 0;
        const auto& request = descriptor(desc);
        require_data(request.colors, request.color_count);
        if (request.color_count == 0 && request.depth == 0)
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_FRAMEBUFFER_EMPTY,
                   "The framebuffer has no attachments");
        const auto& limits = device.physical.properties.limits;
        const auto max_colors = std::min<uint32_t>(
            {KHAOZ_GPU_MAX_COLOR_ATTACHMENTS, limits.maxColorAttachments, limits.maxFragmentOutputAttachments});
        if (request.color_count > max_colors) {
            khaoz_gpu_refusal details{};
            details.invalid_value = request.color_count;
            details.limit = max_colors;
            refuse_attachment(KHAOZ_GPU_REASON_FRAMEBUFFER_COLOR_COUNT, details, "Too many framebuffer attachments");
        }

        auto value = std::make_shared<framebuffer>();
        value->colors.reserve(request.color_count);
        for (uint32_t i = 0; i < request.color_count; ++i)
            value->colors.push_back(
                require_attachment(owner, *value, {request.colors[i], i, abi_u32(KHAOZ_GPU_TEXTURE_RENDER_TARGET)}));
        if (request.depth != 0)
            value->depth = require_attachment(
                owner, *value,
                {request.depth, std::numeric_limits<uint32_t>::max(), abi_u32(KHAOZ_GPU_TEXTURE_DEPTH_STENCIL)});
        const bool width_exceeded = value->extent.width > limits.maxFramebufferWidth;
        if (width_exceeded || value->extent.height > limits.maxFramebufferHeight) {
            khaoz_gpu_refusal details{};
            details.binding = width_exceeded ? 0u : 1u;
            details.invalid_value = width_exceeded ? value->extent.width : value->extent.height;
            details.limit = width_exceeded ? limits.maxFramebufferWidth : limits.maxFramebufferHeight;
            refuse_attachment(KHAOZ_GPU_REASON_FRAMEBUFFER_EXTENT, details,
                              "The framebuffer exceeds adapter dimensions");
        }
        *id = publish_child(device, lock, std::move(value), [&](const auto& child) {
            return registry().add(owner, KHAOZ_GPU_KIND_FRAMEBUFFER, child);
        });
    });
}

// The ABI checks the fixed-width handles against their kinds and owner.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status khaoz::vulkan::legacy::commands_require_recording(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                               khaoz_gpu_refusal* refusal) {
    return with_commands({owner, commands}, refusal, [&](auto&, auto&) { require_recording(owner, commands); });
}

// The ABI checks the fixed-width handles against their kinds and owner.
// NOLINTBEGIN(bugprone-easily-swappable-parameters)
khaoz_status khaoz::vulkan::legacy::commands_set_framebuffer(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                             khaoz_gpu_handle id,
                                                             const khaoz_gpu_attachment_store_desc* stores,
                                                             khaoz_gpu_refusal* refusal) {
    // NOLINTEND(bugprone-easily-swappable-parameters)
    return with_commands({owner, commands}, refusal, [&](auto& device, auto&) {
        const auto work = require_live_recording(device, {owner, commands});
        const auto target = device.resolve_framebuffer(id);
        if (target->presentation != nullptr)
            device.require_current_frame(*work, commands);
        attachment_stores actions{};
        if (stores != nullptr) {
            const auto& request = descriptor(stores);
            if (request.discard_depth > 1 || request.discard_stencil > 1)
                refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT,
                       "A framebuffer store action is invalid");
            actions = {request.discard_color_mask, request.discard_depth != 0, request.discard_stencil != 0};
        }
        work->set_framebuffer(target, actions);
    });
}

// The ABI checks the fixed-width handles against their kinds and owner.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status khaoz::vulkan::legacy::commands_clear_color(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                         const khaoz_gpu_color_clear_desc* clear,
                                                         khaoz_gpu_refusal* refusal) {
    return with_commands({owner, commands}, refusal, [&](auto& device, auto&) {
        const auto work = require_live_recording(device, {owner, commands});
        work->clear_color(descriptor(clear));
    });
}

// The ABI checks the fixed-width handles against their kinds and owner.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status khaoz::vulkan::legacy::commands_clear_depth(khaoz_gpu_handle owner, khaoz_gpu_handle commands, float depth,
                                                         khaoz_gpu_refusal* refusal) {
    return with_commands({owner, commands}, refusal, [&](auto& device, auto&) {
        const auto work = require_live_recording(device, {owner, commands});
        work->clear_depth(depth);
    });
}
