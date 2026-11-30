#pragma once

#include "vulkan.hpp"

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
    static constexpr uint32_t vertex_slots = 16;
    std::array<geometry_binding, vertex_slots> vertices;
    geometry_binding index;
    VkIndexType index_format{VK_INDEX_TYPE_UINT32};
};

constexpr uint32_t index_width(VkIndexType format) noexcept { return format == VK_INDEX_TYPE_UINT16 ? 2u : 4u; }

} // namespace khaoz::vulkan
