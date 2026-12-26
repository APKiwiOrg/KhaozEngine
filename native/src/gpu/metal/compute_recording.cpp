#include "compute_recording.hpp"
#include "device.hpp"

#include <algorithm>

namespace khaoz::metal {
namespace {
using namespace gpu;

struct argument_group {
    std::span<const argument_slot> slots;
    khaoz_gpu_metal_namespace space;
};

using argument_groups = std::array<argument_group, 3>;

khaoz_gpu_metal_namespace namespace_of(const resource_object& resource) noexcept {
    if (std::holds_alternative<std::shared_ptr<buffer>>(resource))
        return KHAOZ_GPU_METAL_NAMESPACE_BUFFER;
    if (std::holds_alternative<std::shared_ptr<texture>>(resource))
        return KHAOZ_GPU_METAL_NAMESPACE_TEXTURE;
    return KHAOZ_GPU_METAL_NAMESPACE_SAMPLER;
}

void require_namespaces(uint32_t set, const resource_layout& layout, const resource_set& bound,
                        const argument_groups& groups) {
    const argument_slot* first{};
    khaoz_gpu_metal_namespace supplied{};
    for (const auto& group : groups) {
        for (const auto& slot : group.slots) {
            if (slot.set != set || slot.binding >= bound.bindings.size() || (first && first->binding <= slot.binding))
                continue;
            const auto actual = namespace_of(bound.bindings[slot.binding].object);
            if (actual != group.space) {
                first = &slot;
                supplied = actual;
            }
        }
    }
    if (!first)
        return;

    khaoz_gpu_refusal details{};
    details.reason = abi_u32(KHAOZ_GPU_REASON_METAL_BINDING_NAMESPACE);
    details.expected_owner = first->set;
    details.binding = first->binding;
    details.shader_stage = abi_u32(KHAOZ_GPU_SHADER_COMPUTE);
    details.actual_kind = layout.elements[first->binding].kind;
    details.expected_kind = abi_u32(supplied);
    details.invalid_value = first->index;
    throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "The bound resource uses a different Metal namespace"};
}

[[noreturn]] void refuse_set(khaoz_gpu_reason reason, uint32_t slot, const char* message) {
    khaoz_gpu_refusal details{};
    details.reason = abi_u32(reason);
    details.binding = slot;
    details.invalid_value = slot;
    throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, message};
}

} // namespace

void compute_recording::close() noexcept {
    if (encoder_) {
        encoder_->endEncoding();
        encoder_.reset();
        pipeline_dirty_ = true;
        sets_.forget_emitted();
    }
}

void compute_recording::bind_pipeline(std::shared_ptr<const compute_pipeline> pipeline) {
    if (pipeline_ != pipeline) {
        pipeline_ = std::move(pipeline);
        pipeline_dirty_ = true;
        sets_.forget_emitted();
    }
}

void compute_recording::bind_set(uint32_t slot, set_binding set) {
    if (slot >= set_limit)
        refuse_set(KHAOZ_GPU_REASON_DRAW_SET_SLOT, slot, "The Metal compute set slot is outside its table");
    if (set.set)
        require_dynamic_element(set, slot);
    sets_.bind(slot, std::move(set));
}

void compute_recording::require_pipeline() const {
    if (!pipeline_)
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_COMPUTE_PIPELINE_NOT_BOUND,
               "No Metal compute pipeline is bound");
}

std::vector<buffer_use> compute_recording::prepare_buffers(uniform_segment segment, bool checked) const {
    if (checked && !sets_.any_changed())
        return {};
    const auto unchanged = [&](uint32_t slot) { return checked && sets_.changed(slot) == argument_sets::change::none; };
    const auto& arguments = pipeline_->arguments;
    const argument_groups groups{{
        {arguments.buffers, KHAOZ_GPU_METAL_NAMESPACE_BUFFER},
        {arguments.textures, KHAOZ_GPU_METAL_NAMESPACE_TEXTURE},
        {arguments.samplers, KHAOZ_GPU_METAL_NAMESPACE_SAMPLER},
    }};
    std::array<bool, set_limit> active_sets{};
    for (const auto& group : groups)
        for (const auto& slot : group.slots)
            active_sets[slot.set] = true;

    for (uint32_t slot = 0; slot < pipeline_->layouts.size(); ++slot) {
        if (!active_sets[slot] || unchanged(slot))
            continue;
        const auto& binding = sets_[slot];
        if (!binding.set)
            refuse_set(KHAOZ_GPU_REASON_DRAW_SET_MISSING, slot, "A required Metal compute set is unbound");
        const auto& layout = *pipeline_->layouts[slot];
        if (!layout.matches(*binding.set->layout)) {
            require_namespaces(slot, layout, *binding.set, groups);
            refuse_set(KHAOZ_GPU_REASON_DRAW_SET_INCOMPATIBLE, slot, "The Metal compute set has a different layout");
        }
    }

    std::vector<buffer_use> uses;
    uses.reserve(pipeline_->arguments.buffers.size());
    for (const auto& slot : pipeline_->arguments.buffers) {
        if (unchanged(slot.set))
            continue;
        const auto& binding = sets_[slot.set];
        validate_buffer_argument(binding, slot, segment);
        const auto argument = buffer_argument(binding, slot.binding, segment.index);
        uses.push_back({argument.resource.window.resource,
                        argument.target,
                        {argument.offset, argument.resource.window.range_bytes}});
    }
    return uses;
}

void compute_recording::emit_arguments(uint32_t segment) const {
    emit_stage_arguments(
        pipeline_->arguments, sets_, segment,
        argument_sink{
            [&](auto objects, auto offsets, auto range) { encoder_->setBuffers(objects, offsets, range); },
            [&](auto offset, auto index) { encoder_->setBufferOffset(offset, index); },
            [&](auto objects, auto range) { encoder_->setTextures(objects, range); },
            [&](auto objects, auto range) { encoder_->setSamplerStates(objects, range); },
        });
}

void compute_recording::dispatch(device& device, recording& work, const dispatch_groups& groups) {
    require_pipeline();
    if (std::ranges::find(groups, 0u) != groups.end())
        return;
    // An open encoder keeps its uses listed, so only a changed set or a new CPU access is checked and listed again.
    const auto cpu_accesses = device.cpu_accesses();
    const bool checked = !pipeline_dirty_ && checked_cpu_accesses_ == cpu_accesses;
    auto buffers = prepare_buffers({.index = work.segment, .alignment = device.uniform_alignment()}, checked);
    if (!buffers.empty()) {
        const std::lock_guard lock(device.state());
        for (const auto& use : buffers)
            require_gpu_access(use);
    }
    work.reserve_uses(buffers.size());
    device.route().require_live();
    if (!encoder_) {
        work.render.pass.close();
        encoder_ = NS::RetainPtr(work.buffer().computeCommandEncoder(MTL::DispatchTypeSerial));
        if (!encoder_)
            refuse_driver(KHAOZ_ERROR_INTERNAL, KHAOZ_GPU_REASON_DRIVER, "Could not open a Metal compute encoder", 0,
                          "computeCommandEncoder");
    }
    if (pipeline_dirty_)
        encoder_->setComputePipelineState(pipeline_->state.get());
    emit_arguments(work.segment);
    encoder_->dispatchThreadgroups(MTL::Size(groups[0], groups[1], groups[2]), pipeline_->threads);
    pipeline_dirty_ = false;
    checked_cpu_accesses_ = cpu_accesses;
    sets_.mark_emitted();
    std::ranges::move(buffers, std::back_inserter(work.uses));
    work.encoded = true;
}

} // namespace khaoz::metal
