#include "graphics_pipeline.hpp"

#include <algorithm>
#include <limits>

namespace khaoz::vulkan {
namespace {

using namespace khaoz::gpu;

struct descriptor_totals {
    uint64_t samplers{};
    uint64_t uniforms{};
    uint64_t dynamic_uniforms{};
    uint64_t storage{};
    uint64_t sampled{};
    uint64_t storage_images{};

    void add(VkDescriptorType type) {
        switch (type) {
        case VK_DESCRIPTOR_TYPE_SAMPLER:
            ++samplers;
            break;
        case VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER:
            ++uniforms;
            break;
        case VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER_DYNAMIC:
            ++dynamic_uniforms;
            break;
        case VK_DESCRIPTOR_TYPE_STORAGE_BUFFER:
            ++storage;
            break;
        case VK_DESCRIPTOR_TYPE_SAMPLED_IMAGE:
            ++sampled;
            break;
        case VK_DESCRIPTOR_TYPE_STORAGE_IMAGE:
            ++storage_images;
            break;
        default:
            break;
        }
    }

    uint64_t uniform_total() const noexcept { return uniforms + dynamic_uniforms; }
    uint64_t resources() const noexcept { return uniform_total() + storage + sampled + storage_images; }
};

struct stage_visibility {
    VkShaderStageFlagBits flag;
    khaoz_gpu_shader_stage stage;
};

constexpr std::array shader_stages{
    stage_visibility{VK_SHADER_STAGE_VERTEX_BIT, KHAOZ_GPU_SHADER_VERTEX},
    stage_visibility{VK_SHADER_STAGE_GEOMETRY_BIT, KHAOZ_GPU_SHADER_GEOMETRY},
    stage_visibility{VK_SHADER_STAGE_TESSELLATION_CONTROL_BIT, KHAOZ_GPU_SHADER_TESSELLATION_CONTROL},
    stage_visibility{VK_SHADER_STAGE_TESSELLATION_EVALUATION_BIT, KHAOZ_GPU_SHADER_TESSELLATION_EVALUATION},
    stage_visibility{VK_SHADER_STAGE_FRAGMENT_BIT, KHAOZ_GPU_SHADER_FRAGMENT},
    stage_visibility{VK_SHADER_STAGE_COMPUTE_BIT, KHAOZ_GPU_SHADER_COMPUTE},
};

struct descriptor_limit {
    khaoz_gpu_pipeline_limit name;
    uint64_t requested;
    uint32_t maximum;
    uint32_t stage{};
};

uint32_t abi_count(uint64_t count) {
    return static_cast<uint32_t>(std::min<uint64_t>(count, std::numeric_limits<uint32_t>::max()));
}

void require_limit(descriptor_limit limit) {
    if (limit.requested <= limit.maximum)
        return;
    khaoz_gpu_refusal details{};
    details.reason = abi_u32(KHAOZ_GPU_REASON_PIPELINE_DESCRIPTOR_LIMIT);
    details.binding = abi_u32(limit.name);
    details.shader_stage = limit.stage;
    details.invalid_value = abi_count(limit.requested);
    details.limit = limit.maximum;
    throw refusal_error{KHAOZ_ERROR_UNSUPPORTED, details, "The pipeline exceeds a descriptor limit"};
}

void require_dynamic_uniform_limit(uint64_t requested, const VkPhysicalDeviceLimits& limits,
                                   const pipeline_set_layouts& sets) {
    if (requested <= limits.maxDescriptorSetUniformBuffersDynamic)
        return;
    khaoz_gpu_refusal details{};
    details.reason = abi_u32(KHAOZ_GPU_REASON_PIPELINE_DYNAMIC_LIMIT);
    details.invalid_value = abi_count(requested);
    details.binding = static_cast<uint32_t>(sets.size());
    details.limit = limits.maxDescriptorSetUniformBuffersDynamic;
    throw refusal_error{KHAOZ_ERROR_UNSUPPORTED, details, "The pipeline exceeds the dynamic uniform limit"};
}

void require_stage_limits(const descriptor_totals& counts, const VkPhysicalDeviceLimits& limits,
                          khaoz_gpu_shader_stage shader_stage, uint32_t color_outputs) {
    const auto stage = abi_u32(shader_stage);
    require_limit(
        {KHAOZ_GPU_PIPELINE_LIMIT_STAGE_SAMPLERS, counts.samplers, limits.maxPerStageDescriptorSamplers, stage});
    require_limit({KHAOZ_GPU_PIPELINE_LIMIT_STAGE_UNIFORM_BUFFERS, counts.uniform_total(),
                   limits.maxPerStageDescriptorUniformBuffers, stage});
    require_limit({KHAOZ_GPU_PIPELINE_LIMIT_STAGE_STORAGE_BUFFERS, counts.storage,
                   limits.maxPerStageDescriptorStorageBuffers, stage});
    require_limit({KHAOZ_GPU_PIPELINE_LIMIT_STAGE_SAMPLED_IMAGES, counts.sampled,
                   limits.maxPerStageDescriptorSampledImages, stage});
    require_limit({KHAOZ_GPU_PIPELINE_LIMIT_STAGE_STORAGE_IMAGES, counts.storage_images,
                   limits.maxPerStageDescriptorStorageImages, stage});
    if (shader_stage == KHAOZ_GPU_SHADER_VERTEX || shader_stage == KHAOZ_GPU_SHADER_FRAGMENT ||
        shader_stage == KHAOZ_GPU_SHADER_COMPUTE) {
        const auto outputs = shader_stage == KHAOZ_GPU_SHADER_FRAGMENT ? color_outputs : 0u;
        require_limit({KHAOZ_GPU_PIPELINE_LIMIT_STAGE_RESOURCES, counts.resources() + outputs,
                       limits.maxPerStageResources, stage});
    }
}

} // namespace

void require_pipeline_set_count(const VkPhysicalDeviceLimits& limits, uint32_t count) {
    require_limit({KHAOZ_GPU_PIPELINE_LIMIT_BOUND_SETS, count, limits.maxBoundDescriptorSets});
}

void require_pipeline_descriptor_limits(const VkPhysicalDeviceLimits& limits, const pipeline_set_layouts& sets,
                                        uint32_t color_outputs) {
    descriptor_totals total;
    std::array<descriptor_totals, shader_stages.size()> per_stage{};
    for (const auto& set : sets) {
        for (const auto& binding : set->bindings) {
            total.add(binding.type);
            for (size_t i = 0; i < shader_stages.size(); ++i) {
                if ((binding.stages & abi_u32(shader_stages[i].flag)) != 0)
                    per_stage[i].add(binding.type);
            }
        }
    }

    require_dynamic_uniform_limit(total.dynamic_uniforms, limits, sets);
    require_limit({KHAOZ_GPU_PIPELINE_LIMIT_LAYOUT_SAMPLERS, total.samplers, limits.maxDescriptorSetSamplers});
    require_limit({KHAOZ_GPU_PIPELINE_LIMIT_LAYOUT_UNIFORM_BUFFERS, total.uniform_total(),
                   limits.maxDescriptorSetUniformBuffers});
    require_limit(
        {KHAOZ_GPU_PIPELINE_LIMIT_LAYOUT_STORAGE_BUFFERS, total.storage, limits.maxDescriptorSetStorageBuffers});
    require_limit(
        {KHAOZ_GPU_PIPELINE_LIMIT_LAYOUT_SAMPLED_IMAGES, total.sampled, limits.maxDescriptorSetSampledImages});
    require_limit(
        {KHAOZ_GPU_PIPELINE_LIMIT_LAYOUT_STORAGE_IMAGES, total.storage_images, limits.maxDescriptorSetStorageImages});
    for (size_t i = 0; i < shader_stages.size(); ++i)
        require_stage_limits(per_stage[i], limits, shader_stages[i].stage, color_outputs);
}

} // namespace khaoz::vulkan
