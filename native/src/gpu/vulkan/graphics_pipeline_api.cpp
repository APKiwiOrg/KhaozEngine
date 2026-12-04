#include "dispatch.hpp"
#include "gpu/legacy_vulkan.hpp"
#include "pipeline_diagnostic_json.hpp"

#include <optional>
#include <set>
#include <utility>

namespace {

using namespace khaoz::gpu;
using namespace khaoz::vulkan;

struct binding_position {
    uint32_t set;
    uint32_t binding;
};

[[noreturn]] void binding_mismatch(binding_position position) {
    khaoz_gpu_refusal details{};
    details.reason = abi_u32(KHAOZ_GPU_REASON_PIPELINE_BINDINGS);
    details.invalid_value = position.set;
    details.binding = position.binding;
    throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "The shader binding and pipeline layout differ"};
}

bool matches(uint32_t kind, VkDescriptorType type) {
    switch (kind) {
    case abi_u32(KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER):
        return type == VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER || type == VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER_DYNAMIC;
    case abi_u32(KHAOZ_GPU_RESOURCE_STRUCTURED_BUFFER_READ_ONLY):
    case abi_u32(KHAOZ_GPU_RESOURCE_STRUCTURED_BUFFER_READ_WRITE):
        return type == VK_DESCRIPTOR_TYPE_STORAGE_BUFFER;
    case abi_u32(KHAOZ_GPU_RESOURCE_TEXTURE_READ_ONLY):
        return type == VK_DESCRIPTOR_TYPE_SAMPLED_IMAGE;
    case abi_u32(KHAOZ_GPU_RESOURCE_TEXTURE_READ_WRITE):
        return type == VK_DESCRIPTOR_TYPE_STORAGE_IMAGE;
    case abi_u32(KHAOZ_GPU_RESOURCE_SAMPLER):
        return type == VK_DESCRIPTOR_TYPE_SAMPLER;
    default:
        return false;
    }
}

void check_bindings(const shader_program& program, const pipeline_set_layouts& sets) {
    std::set<std::pair<uint32_t, uint32_t>> reflected;
    for (const auto& item : program.bindings) {
        if (item.set >= sets.size() || item.binding >= sets[item.set]->bindings.size() ||
            !matches(item.kind, sets[item.set]->bindings[item.binding].type) ||
            !reflected.emplace(item.set, item.binding).second)
            binding_mismatch({item.set, item.binding});
    }
    for (uint32_t set = 0; set < sets.size(); ++set) {
        for (uint32_t binding = 0; binding < sets[set]->bindings.size(); ++binding) {
            if (!reflected.contains({set, binding}))
                binding_mismatch({set, binding});
        }
    }
}

khaoz_status create_pipeline(khaoz_gpu_handle owner, const khaoz_gpu_graphics_pipeline_desc* desc,
                             std::optional<const khaoz_gpu_pipeline_witness_desc*> witness, khaoz_gpu_handle* pipeline,
                             khaoz_gpu_refusal* refusal) {
    return with_device(owner, refusal, [&](auto& device, auto& lock) {
        output(pipeline) = 0;
        const auto& request = descriptor(desc);
        auto construction = witness ? read_pipeline_witness(descriptor(*witness)) : pipeline_witness{};
        const auto program = registry().get<shader_program>(owner, request.program, KHAOZ_GPU_KIND_SHADER_PROGRAM);
        require_data(request.layouts, request.layout_count);
        const auto& limits = device.physical.properties.limits;
        require_pipeline_set_count(limits, request.layout_count);
        pipeline_set_layouts sets;
        sets.reserve(request.layout_count);
        for (const auto handle : std::span(request.layouts, request.layout_count))
            sets.push_back(registry().get<resource_layout>(owner, handle, KHAOZ_GPU_KIND_RESOURCE_LAYOUT));

        auto value = create_child_unlocked(device, lock, [&] {
            auto layouts = std::move(sets);
            check_bindings(*program, layouts);
            require_pipeline_descriptor_limits(limits, layouts, request.color_count);
            return create_graphics_pipeline(device, *program, std::move(layouts), request);
        });
        value->witness = std::move(construction);
        *pipeline = publish_child(device, lock, std::move(value), [&](const auto& child) {
            return registry().add(owner, KHAOZ_GPU_KIND_GRAPHICS_PIPELINE, child);
        });
    });
}

} // namespace

khaoz_status khaoz::vulkan::legacy::graphics_pipeline_create(khaoz_gpu_handle owner,
                                                             const khaoz_gpu_graphics_pipeline_desc* desc,
                                                             khaoz_gpu_handle* pipeline, khaoz_gpu_refusal* refusal) {
    return create_pipeline(owner, desc, std::nullopt, pipeline, refusal);
}

khaoz_status khaoz::vulkan::legacy::graphics_pipeline_create_v2(khaoz_gpu_handle owner,
                                                                const khaoz_gpu_graphics_pipeline_desc* desc,
                                                                const khaoz_gpu_pipeline_witness_desc* witness,
                                                                khaoz_gpu_handle* pipeline,
                                                                khaoz_gpu_refusal* refusal) {
    return create_pipeline(owner, desc, std::optional{witness}, pipeline, refusal);
}
