#pragma once

#include <span>
#include <string_view>
#include <vector>

#include <cstdint>

namespace khaoz::vulkan {

enum class vertex_numeric_class : uint8_t { floating, signed_integer, unsigned_integer, wide };

struct vertex_shader_input {
    uint32_t location;
    vertex_numeric_class numeric;
};

std::vector<vertex_shader_input> reflect_vertex_inputs(std::span<const uint32_t> words, std::string_view entry_point,
                                                       uint32_t max_locations);

} // namespace khaoz::vulkan
