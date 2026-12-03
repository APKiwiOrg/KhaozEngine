#pragma once

#include "vertex_shader_inputs.hpp"
#include "vulkan.hpp"

namespace khaoz::vulkan {

inline constexpr uint32_t portable_vertex_slots = 16;
inline constexpr uint32_t vertex_component_bytes = sizeof(float);

struct adapter;

struct vertex_stream {
    uint32_t slot;
    uint32_t stride;
    uint32_t attribute_end;
    bool per_instance;
};

struct vertex_pipeline_input {
    vertex_pipeline_input(const adapter& physical, const khaoz_gpu_graphics_pipeline_desc& desc,
                          std::span<const vertex_shader_input> shader_inputs);

    std::vector<VkVertexInputBindingDescription> bindings;
    std::vector<VkVertexInputAttributeDescription> attributes;
    std::vector<vertex_stream> streams;
};

} // namespace khaoz::vulkan
