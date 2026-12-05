#include "dispatch.hpp"
#include "gpu/legacy_vulkan.hpp"
#include "resource_set.hpp"
#include "sampler.hpp"
#include "texture.hpp"

#include <array>
#include <utility>

namespace {

using namespace khaoz::gpu;
using namespace khaoz::vulkan;

[[noreturn]] void refuse_binding(khaoz_status status, khaoz_gpu_reason reason, const char* message,
                                 khaoz_gpu_refusal details) {
    details.reason = abi_u32(reason);
    throw refusal_error{status, details, message};
}

VkShaderStageFlags shader_stages(uint32_t stages) {
    constexpr std::array mapping{
        std::pair{KHAOZ_GPU_SHADER_VERTEX, VK_SHADER_STAGE_VERTEX_BIT},
        std::pair{KHAOZ_GPU_SHADER_GEOMETRY, VK_SHADER_STAGE_GEOMETRY_BIT},
        std::pair{KHAOZ_GPU_SHADER_TESSELLATION_CONTROL, VK_SHADER_STAGE_TESSELLATION_CONTROL_BIT},
        std::pair{KHAOZ_GPU_SHADER_TESSELLATION_EVALUATION, VK_SHADER_STAGE_TESSELLATION_EVALUATION_BIT},
        std::pair{KHAOZ_GPU_SHADER_FRAGMENT, VK_SHADER_STAGE_FRAGMENT_BIT},
        std::pair{KHAOZ_GPU_SHADER_COMPUTE, VK_SHADER_STAGE_COMPUTE_BIT},
    };
    VkShaderStageFlags result{};
    for (const auto& [source, target] : mapping) {
        if ((stages & abi_u32(source)) != 0)
            result |= abi_u32(target);
    }
    return result;
}

layout_binding read_element(const khaoz_gpu_resource_layout_element& unvalidated, uint32_t binding) {
    const auto& element = descriptor(&unvalidated);
    khaoz_gpu_refusal details{};
    details.binding = binding;
    details.invalid_value = element.kind;
    if (element.dynamic_offset > 1)
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT, "The dynamic offset flag is invalid");
    if (element.dynamic_offset != 0 && element.kind != abi_u32(KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER)) {
        refuse_binding(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_LAYOUT_DYNAMIC,
                       "Per-draw offsets require a uniform buffer", details);
    }
    if ((element.stages & ~uint32_t{63}) != 0) {
        details.invalid_value = element.stages;
        refuse_binding(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_UNSUPPORTED, "The layout has unknown shader stages",
                       details);
    }
    const auto stages = shader_stages(element.stages);
    switch (element.kind) {
    case abi_u32(KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER):
        return {VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER_DYNAMIC, stages, false, element.dynamic_offset != 0};
    case abi_u32(KHAOZ_GPU_RESOURCE_STRUCTURED_BUFFER_READ_ONLY):
        return {VK_DESCRIPTOR_TYPE_STORAGE_BUFFER, stages};
    case abi_u32(KHAOZ_GPU_RESOURCE_STRUCTURED_BUFFER_READ_WRITE):
        return {VK_DESCRIPTOR_TYPE_STORAGE_BUFFER, stages, true};
    case abi_u32(KHAOZ_GPU_RESOURCE_TEXTURE_READ_ONLY):
        return {VK_DESCRIPTOR_TYPE_SAMPLED_IMAGE, stages};
    case abi_u32(KHAOZ_GPU_RESOURCE_TEXTURE_READ_WRITE):
        return {VK_DESCRIPTOR_TYPE_STORAGE_IMAGE, stages, true};
    case abi_u32(KHAOZ_GPU_RESOURCE_SAMPLER):
        return {VK_DESCRIPTOR_TYPE_SAMPLER, stages};
    default:
        refuse_binding(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT,
                       "The descriptor kind is invalid", details);
    }
}

bound_buffer resolve_buffer(device& owner, khaoz_gpu_handle owner_id, VkDescriptorType type,
                            const khaoz_gpu_resource_binding& binding) {
    auto target = buffer_for(owner_id, binding.resource);
    khaoz_gpu_refusal details{};
    details.subject = binding.resource;
    details.invalid_value = target->size;
    if (binding.range_bytes == 0 || binding.offset > target->size ||
        binding.range_bytes > target->size - binding.offset) {
        refuse_binding(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_SET_BUFFER_WINDOW, "The range exceeds the buffer",
                       details);
    }

    const bool uniform = type != VK_DESCRIPTOR_TYPE_STORAGE_BUFFER;
    constexpr auto storage = abi_u32(KHAOZ_GPU_BUFFER_STRUCTURED_READ) | abi_u32(KHAOZ_GPU_BUFFER_STRUCTURED_WRITE);
    const auto required = uniform ? abi_u32(KHAOZ_GPU_BUFFER_UNIFORM) : storage;
    if ((target->usage & required) == 0) {
        details.invalid_value = target->usage;
        details.required_usage = uniform ? required : abi_u32(KHAOZ_GPU_BUFFER_STRUCTURED_READ);
        refuse_binding(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_SET_BUFFER_USAGE,
                       "The buffer lacks the binding usage", details);
    }

    const auto& limits = owner.physical.properties.limits;
    const auto alignment = uniform ? limits.minUniformBufferOffsetAlignment : limits.minStorageBufferOffsetAlignment;
    if (type != VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER_DYNAMIC && binding.offset % alignment != 0) {
        details.limit = alignment;
        refuse_binding(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_SET_BUFFER_ALIGNMENT,
                       "The buffer offset is not aligned for the binding", details);
    }
    const auto limit = uniform ? limits.maxUniformBufferRange : limits.maxStorageBufferRange;
    if (binding.range_bytes > limit) {
        details.limit = limit;
        refuse_binding(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_SET_BUFFER_LIMIT,
                       "The buffer range exceeds the adapter's descriptor limit", details);
    }

    return {std::move(target), binding.offset, binding.range_bytes};
}

descriptor_resource resolve_resource(device& owner, khaoz_gpu_handle owner_id, VkDescriptorType type,
                                     const khaoz_gpu_resource_binding& binding) {
    const bool storage = type == VK_DESCRIPTOR_TYPE_STORAGE_IMAGE;
    if (type != VK_DESCRIPTOR_TYPE_SAMPLER && type != VK_DESCRIPTOR_TYPE_SAMPLED_IMAGE && !storage)
        return resolve_buffer(owner, owner_id, type, binding);

    if (binding.offset != 0 || binding.range_bytes != 0)
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT,
               "Textures and samplers take no byte range");
    if (type == VK_DESCRIPTOR_TYPE_SAMPLER)
        return registry().get<sampler>(owner_id, binding.resource, KHAOZ_GPU_KIND_SAMPLER);

    auto image = registry().get<texture>(owner_id, binding.resource, KHAOZ_GPU_KIND_TEXTURE);
    if ((storage ? image->storage_view : image->sampled_view) == VK_NULL_HANDLE) {
        khaoz_gpu_refusal details{};
        details.subject = binding.resource;
        details.invalid_value = image->desc.usage;
        details.required_usage = storage
                                     ? abi_u32(KHAOZ_GPU_TEXTURE_STORAGE)
                                     : abi_u32(KHAOZ_GPU_TEXTURE_SAMPLED) | abi_u32(KHAOZ_GPU_TEXTURE_GENERATE_MIPMAPS);
        refuse_binding(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_SET_TEXTURE_USAGE,
                       "The texture lacks the required view", details);
    }
    return image;
}

} // namespace

khaoz_status khaoz::vulkan::legacy::resource_layout_create(khaoz_gpu_handle owner,
                                                           const khaoz_gpu_resource_layout_desc* desc,
                                                           khaoz_gpu_handle* layout, khaoz_gpu_refusal* refusal) {
    return with_device(owner, refusal, [&](auto& device, auto& lock) {
        output(layout) = 0;
        const auto& request = descriptor(desc);
        require_data(request.elements, request.element_count);
        auto value = create_child_unlocked(device, lock, [&] {
            std::vector<layout_binding> bindings;
            bindings.reserve(request.element_count);
            for (uint32_t i = 0; i < request.element_count; ++i)
                bindings.push_back(read_element(request.elements[i], i));
            return device.descriptor_layouts.get_or_create(std::move(bindings));
        });
        *layout = publish_child(device, lock, std::move(value), [&](const auto& child) {
            return registry().add(owner, KHAOZ_GPU_KIND_RESOURCE_LAYOUT, child);
        });
    });
}

khaoz_status khaoz::vulkan::legacy::resource_set_create(khaoz_gpu_handle owner, const khaoz_gpu_resource_set_desc* desc,
                                                        khaoz_gpu_handle* set, khaoz_gpu_refusal* refusal) {
    return with_device(owner, refusal, [&](auto& device, auto& lock) {
        output(set) = 0;
        const auto& request = descriptor(desc);
        const auto layout = registry().get<resource_layout>(owner, request.layout, KHAOZ_GPU_KIND_RESOURCE_LAYOUT);
        if (request.binding_count != layout->bindings.size()) {
            khaoz_gpu_refusal details{};
            details.subject = request.layout;
            details.invalid_value = static_cast<uint32_t>(layout->bindings.size());
            refuse_binding(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_SET_COUNT,
                           "The set resource count does not match its layout", details);
        }
        require_data(request.bindings, request.binding_count);
        std::vector<descriptor_resource> bindings;
        bindings.reserve(request.binding_count);
        for (uint32_t i = 0; i < request.binding_count; ++i) {
            try {
                const auto& entry = descriptor(&request.bindings[i]);
                bindings.push_back(resolve_resource(device, owner, layout->bindings[i].type, entry));
            } catch (refusal_error& error) {
                error.details.binding = i;
                throw;
            }
        }

        auto value = create_child_unlocked(device, lock, [&] {
            auto resources = std::move(bindings);
            return std::make_shared<resource_set>(device, layout, std::move(resources));
        });
        *set = publish_child(device, lock, std::move(value), [&](const auto& child) {
            return registry().add(owner, KHAOZ_GPU_KIND_RESOURCE_SET, child);
        });
    });
}
