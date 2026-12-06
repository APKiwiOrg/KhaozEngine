module "temporalVisibilityProbe.gatherOracle";

import landing12Scene.gatherOracle;
import temporalVisibilityProbe.referenceFullscreen;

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
ReferenceFullscreenVaryings vertexMain(uint vertexId : SV_VertexID)
{
    return referenceFullscreenTriangle(vertexId);
}

float4 encode(uint bits)
{
    return float4(bits & 255u, (bits >> 8u) & 255u, (bits >> 16u) & 255u, bits >> 24u) / 255.0;
}

[shader("fragment")]
GatherBits fragmentMain(ReferenceFullscreenVaryings input)
{
    int2 at = referenceFullscreenPixel(input);
#ifdef GATHER_ORACLE
    uint width, height;
    Source.GetDimensions(width, height);
    float4 values = gatherRedAt(Source, LinearClamp, float2(at + int2(1, 1)) / float2(width, height));
#else
    float4 values = float4(Source.Load(int3(at + int2(0, 1), 0)).r,
        Source.Load(int3(at + int2(1, 1), 0)).r, Source.Load(int3(at + int2(1, 0), 0)).r,
        Source.Load(int3(at, 0)).r);
#endif
    uint4 bits = asuint(values);
    return { encode(bits.x), encode(bits.y), encode(bits.z), encode(bits.w) };
}
