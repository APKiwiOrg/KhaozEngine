#pragma once

#include "gpu/diagnostic_json.hpp"
#include "resources.hpp"
#include "shader_program.hpp"

namespace khaoz::metal {

struct vertex_stream {
    uint32_t stride;
    uint32_t attribute_end{};
    uint32_t instance_step;
};

struct graphics_pipeline {
    graphics_pipeline(MTL::Device& adapter, khaoz_gpu_handle owner, const khaoz_gpu_graphics_pipeline_desc& desc);

    NS::SharedPtr<MTL::RenderPipelineState> render;
    gpu::pipeline_witness witness;
    NS::SharedPtr<MTL::DepthStencilState> depth;
    std::vector<std::shared_ptr<const resource_layout>> layouts;
    std::vector<vertex_stream> streams;
    graphics_arguments arguments;
    std::vector<uint32_t> colors;
    std::optional<uint32_t> depth_format;
    uint32_t samples;
    std::array<float, 4> blend{};
    MTL::PrimitiveType topology{};
    MTL::CullMode cull{};
    MTL::TriangleFillMode fill{};
    MTL::Winding winding{};
    MTL::DepthClipMode clip{};
};

} // namespace khaoz::metal
