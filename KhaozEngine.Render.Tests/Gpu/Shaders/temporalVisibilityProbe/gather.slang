import khaoz.fullscreen;
import khaoz.temporalVisibility;

[[vk::binding(0, 0)]] Texture2D<float4> Source;
[[vk::binding(1, 0)]] SamplerState LinearClamp;

struct GatherBits
{
    [[vk::location(0)]] float4 x : SV_Target0;
    [[vk::location(1)]] float4 y : SV_Target1;
    [[vk::location(2)]] float4 z : SV_Target2;
    [[vk::location(3)]] float4 w : SV_Target3;
};

[shader("vertex")]
FullscreenVaryings vertexMain(uint vertexId : SV_VertexID)
{
    return fullscreenTriangle(vertexId);
}

float4 encode(uint bits)
{
    return float4(bits & 255u, (bits >> 8u) & 255u, (bits >> 16u) & 255u, bits >> 24u) / 255.0;
}

[shader("fragment")]
GatherBits fragmentMain(FullscreenVaryings input)
{
    int2 at = int2(input.position.xy + float2(input.uv.x * 1.0e-30, 0.0));
    uint4 bits = asuint(temporalVisibilityGather(Source, LinearClamp, at + 1, temporalVisibilityTextureSize(Source)));
    return { encode(bits.x), encode(bits.y), encode(bits.z), encode(bits.w) };
}
