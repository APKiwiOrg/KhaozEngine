#pragma once

#include "gfx/types.hpp"

#include <array>
#include <span>

namespace khaoz::render {

// The mesh vertices beside the rigid instances the main pass uploads.
inline constexpr std::array caster_streams{gfx::vertex_stream{64}, gfx::vertex_stream{128, 1}};

inline constexpr auto dissolving_caster_attributes = [] {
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

// A solid program reads no lane past the specular one.
inline constexpr auto solid_caster_attributes = std::span{dissolving_caster_attributes}.first<12>();

} // namespace khaoz::render
