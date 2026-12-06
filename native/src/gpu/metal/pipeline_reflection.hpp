#pragma once

#include "resources.hpp"

namespace khaoz::metal {

std::vector<khaoz_gpu_shader_binding_v2>
reflected_graphics_bindings(const MTL::RenderPipelineReflection& pipeline,
                            std::span<const khaoz_gpu_shader_binding_v2> declared);

std::vector<khaoz_gpu_shader_binding_v2>
reflected_compute_bindings(const MTL::ComputePipelineReflection& pipeline,
                           std::span<const khaoz_gpu_shader_binding_v2> declared);

} // namespace khaoz::metal
