#pragma once

#include <string_view>

namespace khaoz::gpu::test {

inline constexpr std::string_view fullscreen_msl = R"(
#include <metal_stdlib>
using namespace metal;
vertex float4 triangle(uint id [[vertex_id]]) {
    const float2 corners[] = { float2(-1, -1), float2(3, -1), float2(-1, 3) };
    return float4(corners[id], 0, 1);
}
fragment float4 shade() { return float4(1, 0, 0, 1); }
)";

} // namespace khaoz::gpu::test
