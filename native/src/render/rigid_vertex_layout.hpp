#pragma once

#include "gfx/types.hpp"

#include <array>

namespace khaoz::render {

// The model vertices of a mesh and the instances of the frame, as the rigid and the ground programs read them.
inline constexpr std::array rigid_streams{gfx::vertex_stream{64}, gfx::vertex_stream{128, 1}};

inline constexpr auto rigid_attributes = [] {
    using enum gfx::vertex_format;
    return std::array<gfx::vertex_attribute, 15>{{
        {0, 0, float3},
        {0, 12, float3},
        {0, 24, float4},
        {0, 40, float2},
        {0, 48, float4},
        {1, 0, float4},
        {1, 16, float4},
        {1, 32, float4},
        {1, 48, float4},
        {1, 64, float4},
        {1, 80, float4},
        {1, 96, float4},
        {1, 112, float1},
        {1, 116, float2},
        {1, 124, float1},
    }};
}();

} // namespace khaoz::render
