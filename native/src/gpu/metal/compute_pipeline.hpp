#pragma once

#include "resources.hpp"
#include "shader_program.hpp"

namespace khaoz::metal {

struct compute_pipeline {
    compute_pipeline(MTL::Device& adapter, khaoz_gpu_handle owner, const gpu::compute_pipeline_request& request);

    NS::SharedPtr<MTL::ComputePipelineState> state;
    std::vector<std::shared_ptr<const resource_layout>> layouts;
    stage_arguments arguments;
    MTL::Size threads;
};

} // namespace khaoz::metal
