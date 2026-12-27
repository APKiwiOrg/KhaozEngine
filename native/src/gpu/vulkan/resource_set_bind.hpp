#pragma once

#include "gpu/abi.hpp"
#include "gpu/backend_device.hpp"
#include "graphics_draw_state.hpp"
#include "graphics_pipeline.hpp"
#include "memory.hpp"
#include "resource_set.hpp"
#include "texture.hpp"
#include "uniform_front.hpp"

#include <algorithm>

namespace khaoz::vulkan {

struct descriptor_image_use {
    const texture* image;
    VkImageSubresourceRange range;
    VkImageLayout layout;
};

inline descriptor_image_use shader_view(const texture& image, VkDescriptorType type) {
    const bool storage = type == VK_DESCRIPTOR_TYPE_STORAGE_IMAGE;
    return {&image,
            {image.aspects, 0, storage ? 1u : image.desc.mip_levels, 0, image.layers},
            storage ? VK_IMAGE_LAYOUT_GENERAL : VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL};
}

inline void require_set_bind(const resource_set* set, const gpu::resource_set_binding& binding) {
    using namespace gpu;
    const auto slot = binding.slot;
    const auto dynamic_offset = binding.dynamic_offset;
    const auto dynamic_count = set == nullptr ? 0u : set->layout->declared_dynamic_count();
    if (dynamic_offset != 0 && dynamic_count > 1)
        refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_UNSUPPORTED, "A set supports one dynamic uniform");
    if (set != nullptr && dynamic_offset != 0 && dynamic_count == 0) {
        khaoz_gpu_refusal details{};
        details.reason = abi_u32(KHAOZ_GPU_REASON_DRAW_DYNAMIC_ELEMENT);
        details.binding = slot;
        details.invalid_value = dynamic_offset;
        throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "The set declares no dynamic offset"};
    }
    if (slot >= graphics_draw_state::set_slots) {
        khaoz_gpu_refusal details{};
        details.reason = abi_u32(KHAOZ_GPU_REASON_DRAW_SET_SLOT);
        details.invalid_value = slot;
        throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "The resource set slot is out of range"};
    }
}

inline bool uses_resource_set(const resource_layout& layout) noexcept { return !layout.bindings.empty(); }

inline void require_set_layout(const graphics_set_binding& binding, const resource_layout& expected, uint32_t slot) {
    using namespace gpu;
    if (binding.set != nullptr && binding.set->layout->handle == expected.handle)
        return;
    khaoz_gpu_refusal details{};
    details.reason =
        abi_u32(binding.set == nullptr ? KHAOZ_GPU_REASON_DRAW_SET_MISSING : KHAOZ_GPU_REASON_DRAW_SET_INCOMPATIBLE);
    details.binding = slot;
    throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details,
                        "The command requires a resource set matching the pipeline layout"};
}

struct uniform_binding {
    uint32_t set;
    uint32_t binding;
    uint32_t offset;
    uint32_t frame;
};

inline uint32_t dynamic_offset(VkDeviceSize device_alignment, const bound_buffer& window, uniform_binding binding) {
    using namespace gpu;
    const auto alignment = std::max(VkDeviceSize{256}, device_alignment);
    const auto base = window.target->frame_base(binding.frame);
    const auto relative = uint64_t{window.offset} + binding.offset;
    const auto composed = base + relative;
    const bool outside = relative + window.size > window.target->uniform_stride;
    if (!outside && composed % alignment == 0)
        return static_cast<uint32_t>(composed);

    khaoz_gpu_refusal details{};
    details.reason =
        outside ? abi_u32(KHAOZ_GPU_REASON_DRAW_DYNAMIC_RANGE) : abi_u32(KHAOZ_GPU_REASON_DRAW_DYNAMIC_ALIGNMENT);
    details.binding = binding.set;
    details.shader_stage = binding.binding;
    details.dynamic_offset = {base, window.offset, binding.offset, window.size, window.target->uniform_stride};
    details.invalid_value = details.dynamic_offset.caller_offset;
    details.expected_owner = details.dynamic_offset.range_offset;
    details.actual_owner = details.dynamic_offset.range_bytes;
    details.subject = details.dynamic_offset.segment_stride;
    details.limit = alignment;
    throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "The dynamic buffer offset is invalid"};
}

inline bool needs_bind(const graphics_set_binding& bound, uint32_t frame) {
    return bound.set != nullptr &&
           (bound.dirty || (frame != bound.frame && bound.set->layout->dynamic_uniform_count() != 0));
}

inline uint32_t compose_offset(VkDeviceSize alignment, const graphics_set_binding& bound, uint32_t slot,
                               uint32_t binding, uint32_t frame) {
    const auto caller = bound.set->layout->bindings[binding].caller_offset ? bound.offset : 0u;
    return dynamic_offset(alignment, std::get<bound_buffer>(bound.set->resources[binding]),
                          {slot, binding, caller, frame});
}

// A set's fixed ranges stay noted while only its dynamic offset changes.
inline void check_and_note_uniform(uniform_front& front, VkDeviceSize alignment, const graphics_set_binding& bound,
                                   uint32_t slot, uint32_t binding, uint32_t frame) {
    const auto offset = compose_offset(alignment, bound, slot, binding, frame);
    if (bound.noted_frame == frame && !bound.set->layout->bindings[binding].caller_offset)
        return;
    const auto& window = std::get<bound_buffer>(bound.set->resources[binding]);
    front.note_use(*window.target, offset, window.size);
}

struct descriptor_bind_target {
    VkCommandBuffer commands;
    VkPipelineBindPoint point;
    const pipeline_layout& layout;
    VkDeviceSize alignment;
    uint32_t frame;
};

inline void flush_resource_sets(const VolkDeviceTable& api, descriptor_bind_target target,
                                std::span<graphics_set_binding> active, std::vector<uint32_t>& offsets) {
    const auto needs_slot_bind = [&](uint32_t slot) {
        return uses_resource_set(*target.layout.sets[slot]) && needs_bind(active[slot], target.frame);
    };
    uint32_t slot{};
    while (slot < active.size()) {
        if (!needs_slot_bind(slot)) {
            ++slot;
            continue;
        }

        const auto first = slot;
        std::array<VkDescriptorSet, graphics_draw_state::set_slots> sets{};
        offsets.clear();
        do {
            const auto& bound = active[slot];
            sets[slot - first] = bound.set->handle();
            for (uint32_t binding = 0; binding < bound.set->resources.size(); ++binding) {
                if (bound.set->layout->bindings[binding].type == VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER_DYNAMIC)
                    offsets.push_back(compose_offset(target.alignment, bound, slot, binding, target.frame));
            }
            ++slot;
        } while (slot < active.size() && needs_slot_bind(slot));

        api.vkCmdBindDescriptorSets(target.commands, target.point, target.layout.handle, first, slot - first,
                                    sets.data(), static_cast<uint32_t>(offsets.size()), offsets.data());
        for (auto index = first; index < slot; ++index) {
            active[index].dirty = false;
            active[index].frame = target.frame;
        }
    }
}

} // namespace khaoz::vulkan
