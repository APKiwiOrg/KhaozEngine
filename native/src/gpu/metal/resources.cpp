#include "resources.hpp"
#include "api.hpp"
#include "argument_bindings.hpp"
#include "legacy.hpp"

#include <algorithm>

namespace khaoz::metal {
using namespace gpu;
namespace {

struct binding_values {
    uint32_t slot;
    uint32_t actual;
    uint32_t required{};
};

[[noreturn]] void refuse_resource(khaoz_gpu_reason reason, const khaoz_gpu_resource_binding& binding,
                                  binding_values values) {
    khaoz_gpu_refusal details{};
    details.reason = abi_u32(reason);
    details.subject = binding.resource;
    details.binding = values.slot;
    details.invalid_value = values.actual;
    details.required_usage = values.required;
    throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "The resource does not match its Metal layout element"};
}

resource_object create_binding(khaoz_gpu_handle owner, const khaoz_gpu_resource_binding& entry,
                               const khaoz_gpu_resource_layout_element& element, uint32_t slot) {
    switch (element.kind) {
    case abi_u32(KHAOZ_GPU_RESOURCE_TEXTURE_READ_ONLY):
    case abi_u32(KHAOZ_GPU_RESOURCE_TEXTURE_READ_WRITE): {
        auto image = texture_for(owner, entry.resource);
        const auto required = element.kind == abi_u32(KHAOZ_GPU_RESOURCE_TEXTURE_READ_WRITE)
                                  ? abi_u32(KHAOZ_GPU_TEXTURE_STORAGE)
                                  : abi_u32(KHAOZ_GPU_TEXTURE_SAMPLED);
        const auto allowed = required == abi_u32(KHAOZ_GPU_TEXTURE_SAMPLED)
                                 ? required | abi_u32(KHAOZ_GPU_TEXTURE_GENERATE_MIPMAPS)
                                 : required;
        if ((image->desc.usage & allowed) == 0)
            refuse_resource(KHAOZ_GPU_REASON_SET_TEXTURE_USAGE, entry,
                            {.slot = slot, .actual = image->desc.usage, .required = required});
        return image;
    }
    case abi_u32(KHAOZ_GPU_RESOURCE_SAMPLER):
        return registry().get<sampler>(owner, entry.resource, KHAOZ_GPU_KIND_SAMPLER);
    default: {
        auto target = buffer_for(owner, entry.resource);
        constexpr auto read = abi_u32(KHAOZ_GPU_BUFFER_STRUCTURED_READ);
        constexpr auto write = abi_u32(KHAOZ_GPU_BUFFER_STRUCTURED_WRITE);
        const auto required = element.kind == abi_u32(KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER)
                                  ? abi_u32(KHAOZ_GPU_BUFFER_UNIFORM)
                              : element.kind == abi_u32(KHAOZ_GPU_RESOURCE_STRUCTURED_BUFFER_READ_ONLY) ? read
                                                                                                        : write;
        const auto usable = required == read ? read | write : required;
        if ((target->usage & usable) == 0)
            refuse_resource(KHAOZ_GPU_REASON_SET_BUFFER_USAGE, entry,
                            {.slot = slot, .actual = target->usage, .required = required});
        if (entry.range_bytes == 0 || entry.offset > target->logical_size ||
            entry.range_bytes > target->logical_size - entry.offset)
            refuse_resource(KHAOZ_GPU_REASON_SET_BUFFER_WINDOW, entry, {.slot = slot, .actual = target->logical_size});
        return target;
    }
    }
}

struct logical_slot {
    uint32_t set;
    uint32_t binding;
};

[[noreturn]] void refuse_plan(logical_slot slot, const char* message) {
    khaoz_gpu_refusal details{};
    details.reason = abi_u32(KHAOZ_GPU_REASON_PIPELINE_BINDINGS);
    details.invalid_value = slot.set;
    details.binding = slot.binding;
    throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, message};
}

void append_argument(stage_arguments& stage, const khaoz_gpu_shader_binding_v2& row) {
    const argument_slot slot{row.set, row.binding, row.metal_index};
    switch (row.metal_namespace) {
    case abi_u32(KHAOZ_GPU_METAL_NAMESPACE_BUFFER):
        stage.buffers.push_back(slot);
        break;
    case abi_u32(KHAOZ_GPU_METAL_NAMESPACE_TEXTURE):
        stage.textures.push_back(slot);
        break;
    case abi_u32(KHAOZ_GPU_METAL_NAMESPACE_SAMPLER):
        stage.samplers.push_back(slot);
        break;
    default:
        refuse_plan({.set = row.set, .binding = row.binding}, "The reflected Metal argument namespace is invalid");
    }
}

void sort_arguments(stage_arguments& stage) {
    std::ranges::sort(stage.buffers, {}, &argument_slot::index);
    std::ranges::sort(stage.textures, {}, &argument_slot::index);
    std::ranges::sort(stage.samplers, {}, &argument_slot::index);
}

} // namespace

bool resource_layout::matches(const resource_layout& other) const noexcept {
    return std::ranges::equal(elements, other.elements, [](const auto& a, const auto& b) {
        return a.kind == b.kind && a.stages == b.stages && a.dynamic_offset == b.dynamic_offset;
    });
}

std::shared_ptr<const resource_layout> layout_for(khaoz_gpu_handle owner, khaoz_gpu_handle id) {
    return registry().get<resource_layout>(owner, id, KHAOZ_GPU_KIND_RESOURCE_LAYOUT);
}

std::shared_ptr<const resource_set> set_for(khaoz_gpu_handle owner, khaoz_gpu_handle id) {
    return registry().get<resource_set>(owner, id, KHAOZ_GPU_KIND_RESOURCE_SET);
}

void require_layout_shape(std::span<const khaoz_gpu_shader_binding_v2> reflection,
                          std::span<const std::shared_ptr<const resource_layout>> layouts) {
    std::size_t next{};
    for (uint32_t set = 0; set < layouts.size(); ++set) {
        const auto& elements = layouts[set]->elements;
        for (uint32_t binding = 0; binding < elements.size(); ++binding) {
            if (next == reflection.size())
                refuse_plan({.set = set, .binding = binding}, "The Metal layout has no matching shader binding");
            const auto& row = reflection[next++];
            if (row.set != set || row.binding != binding || row.kind != elements[binding].kind)
                refuse_plan({.set = set, .binding = binding}, "The layout disagrees with the reflected Metal binding");
        }
    }
    if (next != reflection.size())
        refuse_plan({.set = reflection[next].set, .binding = reflection[next].binding},
                    "A reflected Metal binding has no matching layout");
}

void require_binding_visibility(const khaoz_gpu_shader_binding_v2& binding, uint32_t declared_stages) {
    if ((binding.stages & ~declared_stages) == 0)
        return;
    khaoz_gpu_refusal details{};
    details.reason = abi_u32(KHAOZ_GPU_REASON_SHADER_BINDING_VISIBILITY);
    details.expected_owner = binding.set;
    details.binding = binding.binding;
    details.actual_kind = binding.kind;
    details.shader_stage = binding.stages;
    details.invalid_value = declared_stages;
    throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "A declared Metal binding omits a stage that uses it"};
}

graphics_arguments plan_arguments(std::span<const khaoz_gpu_shader_binding_v2> reflection,
                                  std::span<const std::shared_ptr<const resource_layout>> layouts,
                                  uint32_t vertex_count) {
    graphics_arguments plan;
    for (const auto& row : reflection) {
        require_binding_visibility(row, layouts[row.set]->elements[row.binding].stages);
        if ((row.stages & abi_u32(KHAOZ_GPU_SHADER_VERTEX)) != 0) {
            if (row.metal_namespace == abi_u32(KHAOZ_GPU_METAL_NAMESPACE_BUFFER) &&
                row.metal_index >= buffer_argument_limit - vertex_count)
                refuse_plan({.set = row.set, .binding = row.binding},
                            "The Metal vertex stream overlaps a reflected buffer");
            append_argument(plan.stages[0], row);
        }
        if ((row.stages & abi_u32(KHAOZ_GPU_SHADER_FRAGMENT)) != 0)
            append_argument(plan.stages[1], row);
    }
    for (auto& stage : plan.stages)
        sort_arguments(stage);
    return plan;
}

stage_arguments plan_compute_arguments(std::span<const khaoz_gpu_shader_binding_v2> reflection,
                                       std::span<const std::shared_ptr<const resource_layout>> layouts) {
    stage_arguments plan;
    for (const auto& row : reflection) {
        require_binding_visibility(row, layouts[row.set]->elements[row.binding].stages);
        if ((row.stages & abi_u32(KHAOZ_GPU_SHADER_COMPUTE)) != 0)
            append_argument(plan, row);
    }
    sort_arguments(plan);
    return plan;
}

void require_dynamic_element(const set_binding& binding, uint32_t slot) {
    if (binding.offset != 0 && !binding.set->layout->has_dynamic) {
        khaoz_gpu_refusal details{};
        details.reason = abi_u32(KHAOZ_GPU_REASON_DRAW_DYNAMIC_ELEMENT);
        details.binding = slot;
        details.invalid_value = binding.offset;
        throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "The Metal set has no dynamic buffer"};
    }
}

void validate_buffer_argument(const set_binding& binding, argument_slot slot, uniform_segment segment) {
    const auto& bound = binding.set->bindings[slot.binding];
    const auto& target = *std::get<std::shared_ptr<buffer>>(bound.object);
    const auto caller = caller_offset(binding, slot.binding);
    const auto ring_base = uint64_t{target.stride} * segment.index;
    const auto range_offset = uint64_t{bound.window.offset} + caller;
    const auto capacity = target.stride == 0 ? target.logical_size : target.stride;
    const bool outside = range_offset + bound.window.range_bytes > capacity;
    const bool misaligned = (ring_base + range_offset) % segment.alignment != 0;
    if (outside || misaligned) {
        khaoz_gpu_refusal details{};
        details.reason =
            abi_u32(outside ? KHAOZ_GPU_REASON_DRAW_DYNAMIC_RANGE : KHAOZ_GPU_REASON_DRAW_DYNAMIC_ALIGNMENT);
        details.binding = slot.set;
        details.shader_stage = slot.binding;
        details.limit = segment.alignment;
        details.subject = target.logical_size;
        details.dynamic_offset = {ring_base, bound.window.offset, caller, bound.window.range_bytes, target.stride};
        throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "The Metal dynamic buffer window is invalid"};
    }
}

void validate_dynamic_binding(const set_binding& binding, uint32_t slot, uniform_segment segment) {
    require_dynamic_element(binding, slot);
    for (uint32_t index = 0; index < binding.set->bindings.size(); ++index) {
        if (std::holds_alternative<std::shared_ptr<buffer>>(binding.set->bindings[index].object))
            validate_buffer_argument(binding, {.set = slot, .binding = index, .index = 0}, segment);
    }
}

} // namespace khaoz::metal

using namespace khaoz::gpu;
using namespace khaoz::metal;

khaoz_status khaoz::metal::legacy::resource_layout_create(khaoz_gpu_handle owner,
                                                          const khaoz_gpu_resource_layout_desc* input,
                                                          khaoz_gpu_handle* id, khaoz_gpu_refusal* refusal) {
    clear_if_present(id);
    return with_device(owner, refusal, [&](auto&) {
        auto& output_id = output(id);
        const auto& desc = descriptor(input);
        require_data(desc.elements, desc.element_count);
        auto layout = std::make_shared<resource_layout>();
        for (uint32_t slot = 0; slot < desc.element_count; ++slot) {
            const auto& element = descriptor(&desc.elements[slot]);
            if (element.kind > abi_u32(KHAOZ_GPU_RESOURCE_SAMPLER) || (element.stages & ~uint32_t{63}) != 0)
                refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT, "Invalid Metal layout element");
            if (element.dynamic_offset != 0) {
                if (element.kind > abi_u32(KHAOZ_GPU_RESOURCE_STRUCTURED_BUFFER_READ_WRITE) ||
                    element.dynamic_offset != 1) {
                    khaoz_gpu_refusal details{};
                    details.reason = abi_u32(KHAOZ_GPU_REASON_LAYOUT_DYNAMIC);
                    details.binding = slot;
                    details.actual_kind = element.kind;
                    throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "Invalid Metal dynamic layout element"};
                }
                layout->has_dynamic = true;
            }
            layout->elements.push_back(element);
        }
        output_id = registry().add(owner, KHAOZ_GPU_KIND_RESOURCE_LAYOUT, layout);
    });
}

khaoz_status khaoz::metal::legacy::resource_set_create(khaoz_gpu_handle owner, const khaoz_gpu_resource_set_desc* input,
                                                       khaoz_gpu_handle* id, khaoz_gpu_refusal* refusal) {
    clear_if_present(id);
    return with_device(owner, refusal, [&](auto&) {
        auto& output_id = output(id);
        const auto& desc = descriptor(input);
        auto layout = layout_for(owner, desc.layout);
        if (layout->elements.size() != desc.binding_count) {
            khaoz_gpu_refusal details{};
            details.reason = abi_u32(KHAOZ_GPU_REASON_SET_COUNT);
            details.invalid_value = desc.binding_count;
            details.limit = static_cast<uint32_t>(layout->elements.size());
            throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "The Metal layout and set counts differ"};
        }
        require_data(desc.bindings, desc.binding_count);
        auto set = std::make_shared<resource_set>();
        set->layout = std::move(layout);
        for (uint32_t slot = 0; slot < desc.binding_count; ++slot) {
            const auto& entry = descriptor(&desc.bindings[slot]);
            set->bindings.push_back({entry, create_binding(owner, entry, set->layout->elements[slot], slot)});
        }
        output_id = registry().add(owner, KHAOZ_GPU_KIND_RESOURCE_SET, set);
    });
}
