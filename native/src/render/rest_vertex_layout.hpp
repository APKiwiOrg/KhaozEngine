#pragma once

#include "gfx/types.hpp"

#include <array>

namespace khaoz::render {

// The rest vertices of a skinned mesh, as every program that deforms them reads them.
inline constexpr std::array rest_streams{gfx::vertex_stream{96}};

inline constexpr auto rest_attributes = [] {
    using enum gfx::vertex_format;
    return std::array<gfx::vertex_attribute, 7>{{
        {0, 0, float3},
        {0, 12, float3},
        {0, 24, float4},
        {0, 40, float2},
        {0, 48, float4},
        {0, 64, float4},
        {0, 80, float4},
    }};
}();

} // namespace khaoz::render
