#include "pipeline_reflection.hpp"

#include <algorithm>

namespace khaoz::metal {
namespace {
using namespace gpu;

std::optional<uint32_t> argument_space(MTL::BindingType type) {
    switch (type) {
    case MTL::BindingTypeBuffer:
        return abi_u32(KHAOZ_GPU_METAL_NAMESPACE_BUFFER);
    case MTL::BindingTypeTexture:
        return abi_u32(KHAOZ_GPU_METAL_NAMESPACE_TEXTURE);
    case MTL::BindingTypeSampler:
        return abi_u32(KHAOZ_GPU_METAL_NAMESPACE_SAMPLER);
    default:
        return std::nullopt;
    }
}

void collect_stage(std::span<khaoz_gpu_shader_binding_v2> rows, const NS::Array& bindings, uint32_t stage) {
    for (NS::UInteger i = 0; i < bindings.count(); ++i) {
        const auto* argument = bindings.object<MTL::Binding>(i);
        if (!argument->isUsed() || !argument->isArgument())
            continue;
        const auto space = argument_space(argument->type());
        const auto index = argument->index();
        const auto row = std::ranges::find_if(rows, [&](const auto& binding) {
            return space == binding.metal_namespace && index == binding.metal_index;
        });
        if (row == rows.end()) {
            khaoz_gpu_refusal details{};
            details.reason = abi_u32(KHAOZ_GPU_REASON_PIPELINE_BINDINGS);
            details.shader_stage = stage;
            details.expected_kind = space.value_or(UINT32_MAX);
            details.invalid_value = static_cast<uint32_t>(index);
            throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details,
                                "An active Metal shader argument has no logical binding"};
        }
        row->stages |= stage;
    }
}

} // namespace

std::vector<khaoz_gpu_shader_binding_v2>
reflected_graphics_bindings(const MTL::RenderPipelineReflection& pipeline,
                            std::span<const khaoz_gpu_shader_binding_v2> declared) {
    std::vector rows(declared.begin(), declared.end());
    for (auto& row : rows)
        row.stages = 0;
    collect_stage(rows, *pipeline.vertexBindings(), abi_u32(KHAOZ_GPU_SHADER_VERTEX));
    collect_stage(rows, *pipeline.fragmentBindings(), abi_u32(KHAOZ_GPU_SHADER_FRAGMENT));
    for (std::size_t i = 0; i < rows.size(); ++i)
        require_binding_visibility(rows[i], declared[i].stages);
    return rows;
}

std::vector<khaoz_gpu_shader_binding_v2>
reflected_compute_bindings(const MTL::ComputePipelineReflection& pipeline,
                           std::span<const khaoz_gpu_shader_binding_v2> declared) {
    std::vector rows(declared.begin(), declared.end());
    for (auto& row : rows)
        row.stages = 0;
    collect_stage(rows, *pipeline.bindings(), abi_u32(KHAOZ_GPU_SHADER_COMPUTE));
    return rows;
}

} // namespace khaoz::metal
