#include "compute_pipeline.hpp"
#include "device.hpp"
#include "resource_set_bind.hpp"
#include "texture.hpp"

#include <algorithm>

namespace khaoz::vulkan {
namespace {
using namespace gpu;
}

void recording::require_compute_pipeline(khaoz_gpu_handle subject) const {
    if (compute_pipeline_ == nullptr)
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_COMPUTE_PIPELINE_NOT_BOUND,
               "Dispatch requires a compute pipeline", subject);
}

void recording::set_compute_pipeline(const std::shared_ptr<const compute_pipeline>& pipeline) {
    if (compute_pipeline_ == pipeline)
        return;

    retain(pipeline);
    finish_rendering();
    const auto& next = pipeline->layout->sets;
    size_t prefix{};
    if (compute_pipeline_ != nullptr) {
        const auto& previous = compute_pipeline_->layout->sets;
        const auto count = std::min(previous.size(), next.size());
        while (prefix < count && previous[prefix]->handle == next[prefix]->handle)
            ++prefix;
    }
    for (size_t i = prefix; i < compute_sets_.size(); ++i)
        compute_sets_[i].dirty = true;

    owner_.api.vkCmdBindPipeline(commands, VK_PIPELINE_BIND_POINT_COMPUTE, pipeline->handle);
    compute_pipeline_ = pipeline;
}

// Slot and offset are distinct parts of a resource binding.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
void recording::set_compute_resource_set(uint32_t slot, const std::shared_ptr<const resource_set>& set,
                                         uint32_t offset) {
    auto& binding = compute_sets_[slot];
    if (binding.set == set && binding.offset == offset)
        return;
    if (set != nullptr && binding.set != set)
        retain_set(set);
    binding = {set, offset, true, 0, binding.set == set ? binding.noted_frame : UINT32_MAX};
}

void recording::dispatch_compute(const gpu::dispatch_groups& groups, uint32_t frame) {
    const auto& layout = *compute_pipeline_->layout;
    const auto count = static_cast<uint32_t>(layout.sets.size());
    const auto active = std::span(compute_sets_).first(count);
    const auto alignment = owner_.physical.properties.limits.minUniformBufferOffsetAlignment;
    size_t total_offsets{};
    bool uses_uniforms{};
    for (uint32_t slot = 0; slot < count; ++slot) {
        auto& bound = active[slot];
        const auto& expected = *layout.sets[slot];
        if (!uses_resource_set(expected))
            continue;
        require_set_layout(bound, expected, slot);
        const auto uniforms = expected.dynamic_uniform_count();
        uses_uniforms = uses_uniforms || uniforms != 0;
        if (needs_bind(bound, frame))
            total_offsets += uniforms;
        for (uint32_t index = 0; index < bound.set->resources.size(); ++index) {
            if (expected.bindings[index].type == VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER_DYNAMIC) {
                check_and_note_uniform(front_, alignment, bound, slot, index, frame);
            }
        }
        bound.noted_frame = frame;
    }

    compute_offsets_.reserve(total_offsets);
    finish_rendering();
    bool dependency{};
    for (uint32_t slot = 0; slot < count; ++slot) {
        if (!uses_resource_set(*layout.sets[slot]))
            continue;
        const auto& binding = active[slot];
        for (size_t i = 0; i < binding.set->resources.size(); ++i) {
            if (const auto* image = std::get_if<std::shared_ptr<texture>>(&binding.set->resources[i])) {
                const auto use = shader_view(**image, binding.set->layout->bindings[i].type);
                transition_texture(*use.image, use.range, {use.layout});
            }
        }
        dependency =
            dependency || shader_access_.needs_barrier(active.subspan(slot, 1), VK_PIPELINE_BIND_POINT_COMPUTE);
    }
    if (dependency)
        shader_access_.order(owner_.api, commands);

    if (uses_uniforms)
        note_uniform_segment(frame);
    flush_resource_sets(owner_.api, {commands, VK_PIPELINE_BIND_POINT_COMPUTE, layout, alignment, frame}, active,
                        compute_offsets_);
    owner_.api.vkCmdDispatch(commands, groups[0], groups[1], groups[2]);
    for (uint32_t slot = 0; slot < count; ++slot) {
        if (uses_resource_set(*layout.sets[slot]))
            shader_access_.note_accesses(active.subspan(slot, 1));
    }
}

} // namespace khaoz::vulkan
