#include "device.hpp"
#include "resource_set_bind.hpp"
#include "texture.hpp"

#include <algorithm>
#include <limits>

namespace khaoz::vulkan {
namespace {

using namespace khaoz::gpu;

constexpr auto absent = std::numeric_limits<uint32_t>::max();
constexpr auto every_set_slot = std::numeric_limits<uint32_t>::max();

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
        {absent - 1, static_cast<uint32_t>(pipeline.colors.size()), static_cast<uint32_t>(target.color_count())});
    for (uint32_t i = 0; i < pipeline.colors.size(); ++i)
        require_output({i, pipeline.colors[i], target.color_format(i)});
    require_output({absent, pipeline.depth.value_or(absent), target.depth_format()});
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
    draw_.settled = false;
}

void recording::set_graphics_resource_set(uint32_t slot, const std::shared_ptr<const resource_set>& set,
                                          uint32_t offset) {
    auto& binding = draw_.sets[slot];
    if (binding.set == set && binding.offset == offset)
        return;
    if (set != nullptr && binding.set != set)
        retain_set(set);
    binding = {set, offset, true, 0, binding.set == set ? binding.noted_frame : UINT32_MAX};
}

uint32_t recording::prepare_draw(const geometry_draw& draw, const khaoz_gpu_draw_indexed_desc* indexed) {
    if (draw_.pipeline == nullptr)
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_GRAPHICS_PIPELINE_NOT_BOUND,
               "The draw requires a graphics pipeline");
    const auto& target = require_framebuffer();
    const auto& pipeline = *draw_.pipeline;
    const auto frame = owner_.uniforms.current();
    const bool settled = draw_.settled && rendering_.active && draw_.frame == frame;
    if (!settled)
        require_outputs(pipeline.outputs, target);
    if (pipeline.layout->sets.size() > draw_.sets.size())
        refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_UNSUPPORTED, "The draw requires unimplemented bindings");

    const auto count = static_cast<uint32_t>(pipeline.layout->sets.size());
    const auto active = std::span(draw_.sets).first(count);
    std::vector<descriptor_image_use> transitions;
    const auto alignment = owner_.physical.properties.limits.minUniformBufferOffsetAlignment;
    size_t offset_count{};
    bool uses_uniforms{};
    bool dependency{};
    bool writes{};
    uint32_t checked{};
    for (uint32_t slot = 0; slot < count; ++slot) {
        auto& binding = draw_.sets[slot];
        const auto& expected = *pipeline.layout->sets[slot];
        if ((settled && !binding.dirty) || (binding.set == nullptr && expected.bindings.empty()))
            continue;
        require_set_layout(binding, expected, slot);
        checked |= uint32_t{1} << slot;
        if (expected.uses_storage()) {
            writes = writes || expected.writes_storage();
            dependency =
                dependency || shader_access_.needs_barrier(active.subspan(slot, 1), VK_PIPELINE_BIND_POINT_GRAPHICS);
        }
        const auto uniforms = expected.dynamic_uniform_count();
        uses_uniforms = uses_uniforms || uniforms != 0;
        if (needs_bind(binding, frame))
            offset_count += uniforms;
        for (uint32_t i = 0; i < binding.set->resources.size(); ++i) {
            const auto& resource = binding.set->resources[i];
            if (expected.bindings[i].type == VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER_DYNAMIC)
                check_and_note_uniform(front_, alignment, binding, slot, i, frame);
            if (const auto* image = std::get_if<std::shared_ptr<texture>>(&resource)) {
                if (is_attachment(target, **image)) {
                    khaoz_gpu_refusal details{};
                    details.reason = abi_u32(KHAOZ_GPU_REASON_DRAW_ATTACHMENT_SAMPLED);
                    details.binding = slot;
                    details.shader_stage = i;
                    throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details,
                                        "The draw samples a bound framebuffer attachment"};
                }
                const auto use = shader_view(**image, expected.bindings[i].type);
                if (layouts_.needs_layout({(*image)->handle, use.range, (*image)->resting}, use.layout))
                    transitions.push_back(use);
            }
        }
        binding.noted_frame = frame;
    }
    require_geometry(draw, indexed);
    draw_.offsets.reserve(offset_count);
    if (rendering_.active && (dependency || !transitions.empty()))
        finish_rendering();
    if (dependency)
        shader_access_.order(owner_.api, commands);
    for (const auto& use : transitions)
        transition_texture(*use.image, use.range, {use.layout});
    prepare_rendering();
    flush_geometry();
    if (uses_uniforms)
        note_uniform_segment(frame);
    if (checked != 0)
        flush_resource_sets(owner_.api,
                            {commands, VK_PIPELINE_BIND_POINT_GRAPHICS, pipeline.layout->handle, alignment, frame},
                            active, draw_.offsets);
    draw_.frame = frame;
    draw_.settled = !writes && transitions.empty();
    // An ordered dependency forgets the accesses before it, so the sets that did not change are noted again.
    return dependency ? every_set_slot : checked;
}

void recording::note_draw(uint32_t slots) {
    const auto active = std::span(draw_.sets).first(draw_.pipeline->layout->sets.size());
    for (uint32_t slot = 0; slot < active.size(); ++slot) {
        if ((slots & (uint32_t{1} << slot)) != 0 && draw_.pipeline->layout->sets[slot]->uses_storage())
            shader_access_.note_accesses(active.subspan(slot, 1));
    }
}

void recording::draw(const khaoz_gpu_draw_desc& request) {
    const auto slots =
        prepare_draw({request.vertex_count, request.instance_count, request.first_vertex, request.first_instance});
    owner_.api.vkCmdDraw(commands, request.vertex_count, request.instance_count, request.first_vertex,
                         request.first_instance);
    note_draw(slots);
}

void recording::draw_indexed(const khaoz_gpu_draw_indexed_desc& request) {
    const auto slots = prepare_draw({request.index_count, request.instance_count, 0, request.first_instance}, &request);
    owner_.api.vkCmdDrawIndexed(commands, request.index_count, request.instance_count, request.first_index,
                                request.vertex_offset, request.first_instance);
    note_draw(slots);
}

} // namespace khaoz::vulkan
