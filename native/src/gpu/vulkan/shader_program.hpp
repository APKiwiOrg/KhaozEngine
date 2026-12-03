#pragma once

#include "vertex_shader_inputs.hpp"
#include "vulkan.hpp"

#include <string>

namespace khaoz::vulkan {

struct shader_stage {
    VkShaderModule module{};
    std::string entry_point;
};

struct shader_program {
    shader_stage vertex;
    shader_stage fragment;
    std::vector<khaoz_gpu_shader_binding> bindings;
    std::vector<vertex_shader_input> vertex_inputs;
};

} // namespace khaoz::vulkan
