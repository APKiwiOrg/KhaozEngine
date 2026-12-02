#pragma once

#include "vertex_pipeline_input.hpp"

#include <array>
#include <memory>

namespace khaoz::vulkan {

class buffer;

struct geometry_binding {
    std::shared_ptr<buffer> resource;
    uint32_t offset{};
    bool dirty{};
};

struct geometry_bindings {
    std::array<geometry_binding, portable_vertex_slots> vertices;
    geometry_binding index;
    VkIndexType index_format{VK_INDEX_TYPE_UINT32};
};

struct geometry_draw {
    uint32_t vertex_count;
    uint32_t instance_count;
    uint32_t first_vertex;
    uint32_t first_instance;
};

constexpr uint32_t index_width(VkIndexType format) noexcept { return format == VK_INDEX_TYPE_UINT16 ? 2u : 4u; }

} // namespace khaoz::vulkan
