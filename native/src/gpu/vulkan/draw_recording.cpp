#include "device.hpp"
#include "resource_set.hpp"
#include "texture.hpp"

#include <algorithm>
#include <limits>

namespace khaoz::vulkan {
namespace {

using namespace khaoz::gpu;

constexpr auto absent = std::numeric_limits<uint32_t>::max();

struct output_comparison {
    uint32_t attachment;
    uint32_t pipeline;
    uint32_t framebuffer;
};

void require_output(output_comparison output) {
    if (output.pipeline == output.framebuffer)
        return;
    khaoz_gpu_refusal details{};
    details.reason = abi_u32(KHAOZ_GPU_REASON_PIPELINE_FRAMEBUFFER);
    details.binding = output.attachment;
    details.required_usage = output.pipeline;
    details.invalid_value = output.framebuffer;
    throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "The graphics pipeline and framebuffer outputs differ"};
}

void require_outputs(const graphics_pipeline_outputs& pipeline, const framebuffer& target) {
    require_output(
        {absent - 1, static_cast<uint32_t>(pipeline.colors.size()), static_cast<uint32_t>(target.colors.size())});
    for (uint32_t i = 0; i < pipeline.colors.size(); ++i)
        require_output({i, pipeline.colors[i], target.colors[i]->desc.format});
    require_output(
        {absent, pipeline.depth.value_or(absent), target.depth != nullptr ? target.depth->desc.format : absent});
    if (pipeline.sample_count != target.sample_count) {
        khaoz_gpu_refusal details{};
        details.reason = abi_u32(KHAOZ_GPU_REASON_PIPELINE_FRAMEBUFFER);
        details.binding = absent;
        details.required_usage = absent;
        details.invalid_value = absent;
        throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details,
                            "The graphics pipeline and framebuffer sample counts differ"};
    }
}

bool is_attachment(const framebuffer& target, const texture& image) {
    return target.depth.get() == &image ||
           std::ranges::any_of(target.colors, [&](const auto& color) { return color.get() == &image; });
}

void require_set_layout(const graphics_set_binding& binding, const resource_layout& expected, uint32_t slot) {
    if (binding.set != nullptr && binding.set->layout->handle == expected.handle)
        return;
    khaoz_gpu_refusal details{};
    details.reason =
        abi_u32(binding.set == nullptr ? KHAOZ_GPU_REASON_DRAW_SET_MISSING : KHAOZ_GPU_REASON_DRAW_SET_INCOMPATIBLE);
    details.binding = slot;
    throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details,
                        "The draw requires a resource set matching the pipeline layout"};
}

struct uniform_binding {
    uint32_t set;
    uint32_t binding;
    uint32_t offset;
};

void require_dynamic_window(const device& owner, const bound_buffer& window, uniform_binding binding) {
    const auto alignment =
        std::max(VkDeviceSize{256}, owner.physical.properties.limits.minUniformBufferOffsetAlignment);
    const auto composed = uint64_t{window.offset} + binding.offset;
    const bool outside = composed + window.size > window.target->size;
    if (!outside && composed % alignment == 0)
        return;

    khaoz_gpu_refusal details{};
    details.reason =
        outside ? abi_u32(KHAOZ_GPU_REASON_DRAW_DYNAMIC_RANGE) : abi_u32(KHAOZ_GPU_REASON_DRAW_DYNAMIC_ALIGNMENT);
    details.binding = binding.set;
    details.shader_stage = binding.binding;
    details.dynamic_offset = {0, window.offset, binding.offset, window.size, window.target->size};
    details.invalid_value = details.dynamic_offset.caller_offset;
    details.expected_owner = details.dynamic_offset.range_offset;
    details.actual_owner = details.dynamic_offset.range_bytes;
    details.subject = details.dynamic_offset.segment_stride;
    details.limit = alignment;
    throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "The dynamic buffer offset is invalid"};
}

} // namespace

void recording::set_pipeline(const std::shared_ptr<const graphics_pipeline>& pipeline) {
    if (draw_.pipeline == pipeline)
        return;

    retain(pipeline);
    const auto& next = pipeline->layout->sets;
    size_t prefix{};
    if (draw_.pipeline != nullptr) {
        const auto& previous = draw_.pipeline->layout->sets;
        const auto count = std::min(previous.size(), next.size());
        while (prefix < count && previous[prefix]->handle == next[prefix]->handle)
            ++prefix;
    }
    for (size_t i = prefix; i < draw_.sets.size(); ++i)
        draw_.sets[i].dirty = true;

    owner_.api.vkCmdBindPipeline(commands, VK_PIPELINE_BIND_POINT_GRAPHICS, pipeline->handle);
    draw_.pipeline = pipeline;
}

void recording::set_graphics_resource_set(uint32_t slot, const std::shared_ptr<const resource_set>& set,
                                          uint32_t offset) {
    auto& binding = draw_.sets[slot];
    if (binding.set == set && binding.offset == offset)
        return;
    if (set != nullptr && binding.set != set) {
        retain(set);
        for (const auto& resource : set->resources) {
            if (const auto* buffer = std::get_if<bound_buffer>(&resource))
                buffers.insert(buffer->target);
        }
    }
    binding = {set, offset, true};
}

void recording::prepare_draw(const geometry_draw& draw, const khaoz_gpu_draw_indexed_desc* indexed) {
    if (draw_.pipeline == nullptr)
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_GRAPHICS_PIPELINE_NOT_BOUND,
               "The draw requires a graphics pipeline");
    const auto& target = require_framebuffer();
    const auto& pipeline = *draw_.pipeline;
    require_outputs(pipeline.outputs, target);
    if (pipeline.layout->sets.size() > draw_.sets.size())
        refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_UNSUPPORTED, "The draw requires unimplemented bindings");

    const auto count = static_cast<uint32_t>(pipeline.layout->sets.size());
    std::vector<const texture*> sampled;
    size_t offset_count{};
    for (uint32_t slot = 0; slot < count; ++slot) {
        const auto& binding = draw_.sets[slot];
        const auto& expected = *pipeline.layout->sets[slot];
        if (binding.set == nullptr && expected.bindings.empty())
            continue;
        require_set_layout(binding, expected, slot);
        if (binding.dirty)
            offset_count += expected.dynamic_uniform_count();
        for (uint32_t i = 0; i < binding.set->resources.size(); ++i) {
            const auto& resource = binding.set->resources[i];
            if (expected.bindings[i].type == VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER_DYNAMIC)
                require_dynamic_window(owner_, std::get<bound_buffer>(resource), {slot, i, binding.offset});
            if (const auto* image = std::get_if<std::shared_ptr<texture>>(&resource)) {
                if (is_attachment(target, **image)) {
                    khaoz_gpu_refusal details{};
                    details.reason = abi_u32(KHAOZ_GPU_REASON_DRAW_ATTACHMENT_SAMPLED);
                    details.binding = slot;
                    details.shader_stage = i;
                    throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details,
                                        "The draw samples a bound framebuffer attachment"};
                }
                if (layouts_.needs_layout((*image)->handle, (*image)->resting))
                    sampled.push_back(image->get());
            }
        }
    }
    require_geometry(draw, indexed);
    draw_.offsets.reserve(offset_count);
    if (rendering_.active && !sampled.empty())
        finish_rendering();
    for (const auto* image : sampled) {
        transition_texture(*image, {image->aspects, 0, image->desc.mip_levels, 0, image->layers}, {image->resting});
    }
    prepare_rendering();
    flush_geometry();
    flush_graphics_sets(count);
}

void recording::draw(const khaoz_gpu_draw_desc& request) {
    prepare_draw({request.vertex_count, request.instance_count, request.first_vertex, request.first_instance});
    owner_.api.vkCmdDraw(commands, request.vertex_count, request.instance_count, request.first_vertex,
                         request.first_instance);
}

void recording::draw_indexed(const khaoz_gpu_draw_indexed_desc& request) {
    prepare_draw({request.index_count, request.instance_count, 0, request.first_instance}, &request);
    owner_.api.vkCmdDrawIndexed(commands, request.index_count, request.instance_count, request.first_index,
                                request.vertex_offset, request.first_instance);
}

void recording::flush_graphics_sets(uint32_t count) {
    uint32_t slot{};
    while (slot < count) {
        if (!draw_.sets[slot].dirty || draw_.sets[slot].set == nullptr) {
            ++slot;
            continue;
        }

        const auto first = slot;
        std::array<VkDescriptorSet, graphics_draw_state::set_slots> sets{};
        auto& offsets = draw_.offsets;
        offsets.clear();
        do {
            auto& binding = draw_.sets[slot];
            sets[slot - first] = binding.set->handle();
            offsets.insert(offsets.end(), binding.set->layout->dynamic_uniform_count(), binding.offset);
            binding.dirty = false;
            ++slot;
        } while (slot < count && draw_.sets[slot].dirty && draw_.sets[slot].set != nullptr);

        owner_.api.vkCmdBindDescriptorSets(commands, VK_PIPELINE_BIND_POINT_GRAPHICS, draw_.pipeline->layout->handle,
                                           first, slot - first, sets.data(), static_cast<uint32_t>(offsets.size()),
                                           offsets.data());
    }
}

} // namespace khaoz::vulkan
