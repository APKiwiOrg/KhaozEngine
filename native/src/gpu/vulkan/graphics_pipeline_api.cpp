#include "dispatch.hpp"

#include <algorithm>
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
        return type == VK_DESCRIPTOR_TYPE_STORAGE_BUFFER;
    case abi_u32(KHAOZ_GPU_RESOURCE_TEXTURE_READ_ONLY):
        return type == VK_DESCRIPTOR_TYPE_SAMPLED_IMAGE;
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

void check_dynamic_limit(const pipeline_set_layouts& sets, uint32_t limit) {
    constexpr auto dynamic_type = std::ranges::find(descriptor_types, VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER_DYNAMIC);
    constexpr auto type_index = static_cast<size_t>(dynamic_type - descriptor_types.begin());
    uint32_t dynamic{};
    for (const auto& layout : sets)
        dynamic += layout->counts[type_index];
    if (dynamic <= limit)
        return;

    khaoz_gpu_refusal details{};
    details.reason = abi_u32(KHAOZ_GPU_REASON_PIPELINE_DYNAMIC_LIMIT);
    details.invalid_value = dynamic;
    details.binding = static_cast<uint32_t>(sets.size());
    details.limit = limit;
    throw refusal_error{KHAOZ_ERROR_UNSUPPORTED, details, "The pipeline exceeds the dynamic uniform limit"};
}

} // namespace

khaoz_status KHAOZ_CALL khaoz_gpu_graphics_pipeline_create(khaoz_gpu_handle owner,
                                                           const khaoz_gpu_graphics_pipeline_desc* desc,
                                                           khaoz_gpu_handle* pipeline, khaoz_gpu_refusal* refusal) {
    return with_device(owner, refusal, [&](auto& device, auto& lock) {
        output(pipeline) = 0;
        const auto& request = descriptor(desc);
        const auto program = registry().get<shader_program>(owner, request.program, KHAOZ_GPU_KIND_SHADER_PROGRAM);
        require_data(request.layouts, request.layout_count);
        const auto& limits = device.physical.properties.limits;
        if (request.layout_count > limits.maxBoundDescriptorSets)
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT,
                   "The pipeline exceeds the bound descriptor set limit");
        pipeline_set_layouts sets;
        sets.reserve(request.layout_count);
        for (const auto handle : std::span(request.layouts, request.layout_count))
            sets.push_back(registry().get<resource_layout>(owner, handle, KHAOZ_GPU_KIND_RESOURCE_LAYOUT));

        auto value = create_child_unlocked(device, lock, [&] {
            auto layouts = std::move(sets);
            check_bindings(*program, layouts);
            check_dynamic_limit(layouts, limits.maxDescriptorSetUniformBuffersDynamic);
            return create_graphics_pipeline(device, *program, std::move(layouts), request);
        });
        *pipeline = publish_child(device, lock, std::move(value), [&](const auto& child) {
            return registry().add(owner, KHAOZ_GPU_KIND_GRAPHICS_PIPELINE, child);
        });
    });
}
