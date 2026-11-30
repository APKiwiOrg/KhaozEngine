#include "vertex_pipeline_input.hpp"
#include "dispatch.hpp"

#include <algorithm>
#include <array>

namespace khaoz::vulkan {
namespace {

using namespace khaoz::gpu;

void require_vertex_limits(bool valid) {
    if (!valid)
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT,
               "The vertex layout exceeds the adapter limits");
}

struct vertex_refusal_fields {
    uint32_t binding;
    uint32_t value{};
};

[[noreturn]] void vertex_refusal(khaoz_gpu_reason reason, vertex_refusal_fields fields, const char* message) {
    khaoz_gpu_refusal details{};
    details.reason = abi_u32(reason);
    details.binding = fields.binding;
    details.invalid_value = fields.value;
    throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, message};
}

void require_portability(bool supported, khaoz_gpu_pipeline_field field) {
    if (!supported) {
        khaoz_gpu_refusal details{};
        details.reason = abi_u32(KHAOZ_GPU_REASON_PIPELINE_FEATURE);
        details.binding = abi_u32(field);
        throw refusal_error{KHAOZ_ERROR_UNSUPPORTED, details, "The vertex layout violates the portability subset"};
    }
}

void require_slot_count(uint32_t count) {
    if (count <= portable_vertex_slots)
        return;
    khaoz_gpu_refusal details{};
    details.reason = abi_u32(KHAOZ_GPU_REASON_VERTEX_SLOT);
    details.invalid_value = count - 1;
    details.limit = portable_vertex_slots - 1;
    throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "The vertex layout exceeds the portable slot range"};
}

struct vertex_format {
    VkFormat format;
    uint32_t bytes;
    vertex_numeric_class numeric = vertex_numeric_class::floating;
};

vertex_format describe_format(uint32_t index) {
    constexpr std::array formats{
        vertex_format{VK_FORMAT_R32_SFLOAT, vertex_component_bytes},
        vertex_format{VK_FORMAT_R32G32_SFLOAT, 2 * vertex_component_bytes},
        vertex_format{VK_FORMAT_R32G32B32_SFLOAT, 3 * vertex_component_bytes},
        vertex_format{VK_FORMAT_R32G32B32A32_SFLOAT, 4 * vertex_component_bytes},
    };
    if (index >= formats.size())
        vertex_refusal(KHAOZ_GPU_REASON_PIPELINE_ENUM, {abi_u32(KHAOZ_GPU_PIPELINE_FIELD_VERTEX_FORMAT), index},
                       "The vertex element format is invalid");
    return formats[index];
}

} // namespace

vertex_pipeline_input::vertex_pipeline_input(const adapter& physical, const khaoz_gpu_graphics_pipeline_desc& desc,
                                             std::span<const vertex_shader_input> shader_inputs) {
    require_data(desc.vertex_bindings, desc.vertex_binding_count);
    require_data(desc.vertex_attributes, desc.vertex_attribute_count);
    const auto& limits = physical.properties.limits;
    require_slot_count(desc.vertex_binding_count);
    require_vertex_limits(desc.vertex_binding_count <= limits.maxVertexInputBindings &&
                          desc.vertex_attribute_count <= limits.maxVertexInputAttributes);

    auto declared_bindings = std::span(desc.vertex_bindings, desc.vertex_binding_count);
    auto declared_attributes = std::span(desc.vertex_attributes, desc.vertex_attribute_count);
    for (const auto& field : declared_bindings) {
        const auto& binding = descriptor(&field);
        require_vertex_limits(binding.stride <= limits.maxVertexInputBindingStride && binding.per_instance <= 1);
    }

    std::vector<vertex_format> formats;
    formats.reserve(declared_attributes.size());
    std::vector<uint32_t> attribute_ends(declared_bindings.size());
    for (const auto& field : declared_attributes) {
        const auto location = static_cast<uint32_t>(formats.size());
        const auto& attribute = descriptor(&field);
        require_vertex_limits(attribute.binding < declared_bindings.size() &&
                              attribute.offset <= limits.maxVertexInputAttributeOffset);
        const auto format = describe_format(attribute.format);
        if (attribute.offset % vertex_component_bytes != 0)
            vertex_refusal(KHAOZ_GPU_REASON_VERTEX_ATTRIBUTE_ALIGNMENT, {location, attribute.offset},
                           "The vertex attribute offset is not component aligned");
        const auto end = uint64_t{attribute.offset} + format.bytes;
        require_vertex_limits(end <= UINT32_MAX);
        attribute_ends[attribute.binding] = std::max(attribute_ends[attribute.binding], static_cast<uint32_t>(end));
        formats.push_back(format);
    }

    for (uint32_t slot = 0; slot < declared_bindings.size(); ++slot) {
        const auto stride = declared_bindings[slot].stride;
        if (attribute_ends[slot] == 0)
            continue;
        if (stride % vertex_component_bytes != 0)
            vertex_refusal(KHAOZ_GPU_REASON_VERTEX_STRIDE_ALIGNMENT, {slot, stride},
                           "The vertex stream stride is not component aligned");
        if (physical.portability_subset) {
            const auto alignment = physical.vertex_stride_alignment;
            require_portability(stride >= alignment && stride % alignment == 0,
                                KHAOZ_GPU_PIPELINE_FIELD_PORTABILITY_STRIDE);
            require_portability(attribute_ends[slot] <= stride, KHAOZ_GPU_PIPELINE_FIELD_PORTABILITY_ATTRIBUTE);
        }
    }

    std::ranges::fill(attribute_ends, 0u);
    for (const auto& input : shader_inputs) {
        if (input.location >= declared_attributes.size())
            vertex_refusal(KHAOZ_GPU_REASON_VERTEX_INPUT_MISSING, {input.location},
                           "The vertex shader input has no layout attribute");
        const auto& format = formats[input.location];
        if (input.numeric != format.numeric)
            vertex_refusal(KHAOZ_GPU_REASON_VERTEX_INPUT_TYPE, {input.location},
                           "The vertex shader input and layout attribute have different numeric classes");
        if (!attributes.empty() && attributes.back().location == input.location)
            continue;
        const auto& attribute = declared_attributes[input.location];
        attributes.push_back({input.location, attribute.binding, format.format, attribute.offset});
        auto& end = attribute_ends[attribute.binding];
        end = std::max(end, attribute.offset + format.bytes);
    }

    for (uint32_t slot = 0; slot < declared_bindings.size(); ++slot) {
        if (attribute_ends[slot] == 0)
            continue;
        const auto& binding = declared_bindings[slot];
        const bool per_instance = binding.per_instance != 0;
        bindings.push_back(
            {slot, binding.stride, per_instance ? VK_VERTEX_INPUT_RATE_INSTANCE : VK_VERTEX_INPUT_RATE_VERTEX});
        streams.push_back({slot, binding.stride, attribute_ends[slot], per_instance});
    }
}

} // namespace khaoz::vulkan
