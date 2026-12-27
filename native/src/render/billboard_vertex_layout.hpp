#pragma once

#include "effect_geometry.hpp"
#include "gfx/types.hpp"

#include <array>
#include <cstddef>

namespace khaoz::render {

inline constexpr std::array billboard_streams{gfx::vertex_stream{sizeof(billboard_vertex)}};
inline constexpr std::array billboard_attributes{
    gfx::vertex_attribute{0, offsetof(billboard_vertex, position), gfx::vertex_format::float3},
    gfx::vertex_attribute{0, offsetof(billboard_vertex, uv), gfx::vertex_format::float2},
    gfx::vertex_attribute{0, offsetof(billboard_vertex, color), gfx::vertex_format::float4}};

} // namespace khaoz::render
