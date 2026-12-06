#include "compute_pipeline.hpp"
#include "driver_refusal.hpp"
#include "pipeline_reflection.hpp"

namespace khaoz::metal {
namespace {
using namespace gpu;

struct local_axis_limit {
    uint32_t axis;
    uint32_t value;
    NS::UInteger limit;
};

[[noreturn]] void refuse_local_size(local_axis_limit rejected) {
    khaoz_gpu_refusal details{};
    details.reason = abi_u32(KHAOZ_GPU_REASON_WORKGROUP_DIMENSION);
    details.shader_stage = abi_u32(KHAOZ_GPU_SHADER_COMPUTE);
    details.binding = rejected.axis;
    details.invalid_value = rejected.value;
    details.limit = rejected.limit;
    throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "The Metal kernel local size exceeds its limit"};
}

void require_axis_limits(const dispatch_groups& local, MTL::Size maximum) {
    const std::array limits{maximum.width, maximum.height, maximum.depth};
    for (uint32_t axis = 0; axis < local.size(); ++axis)
        if (local[axis] > limits[axis])
            refuse_local_size({.axis = axis, .value = local[axis], .limit = limits[axis]});
}

void require_total_limit(const dispatch_groups& local, NS::UInteger maximum) {
    NS::UInteger remaining = maximum;
    for (uint32_t axis = 0; axis < local.size(); ++axis) {
        if (local[axis] > remaining)
            refuse_local_size({.axis = axis, .value = local[axis], .limit = remaining});
        remaining /= local[axis];
    }
}

} // namespace

compute_pipeline::compute_pipeline(MTL::Device& adapter, khaoz_gpu_handle owner,
                                   const gpu::compute_pipeline_request& request) {
    if (request.layouts.size() > set_limit)
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT, "Too many Metal compute layouts");
    const auto program = registry().get<shader_program>(owner, request.program, KHAOZ_GPU_KIND_COMPUTE_PROGRAM);
    layouts.reserve(request.layouts.size());
    for (const auto id : request.layouts)
        layouts.push_back(layout_for(owner, id));
    require_layout_shape(program->bindings, layouts);
    const auto& local = program->workgroup;
    require_axis_limits(local, adapter.maxThreadsPerThreadgroup());

    NS::Error* error{};
    MTL::AutoreleasedComputePipelineReflection reflection{};
    state = NS::TransferPtr(adapter.newComputePipelineState(program->stages[0]->function.get(),
                                                            MTL::PipelineOptionBindingInfo, &reflection, &error));
    if (!state || reflection == nullptr)
        refuse_apple(KHAOZ_GPU_REASON_DRIVER, error, "newComputePipelineState");
    require_total_limit(local, state->maxTotalThreadsPerThreadgroup());
    const auto bindings = reflected_compute_bindings(*reflection, program->bindings);
    arguments = plan_compute_arguments(bindings, layouts);
    threads = MTL::Size(local[0], local[1], local[2]);
}

} // namespace khaoz::metal
