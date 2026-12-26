#pragma once

#include "gfx/types.hpp"
#include "khaoz/khaoz_assets.h"

#include <array>

namespace khaoz::render {

// The mesh vertices beside the placed instances, as every program that moves plants reads them.
inline constexpr std::array foliage_streams{gfx::vertex_stream{64},
                                            gfx::vertex_stream{KHAOZ_ASSETS_FOLIAGE_INSTANCE_BYTES, 1}};

inline constexpr auto foliage_attributes = [] {
    using enum gfx::vertex_format;
    return std::array<gfx::vertex_attribute, 11>{{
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
    }};
}();

} // namespace khaoz::render
