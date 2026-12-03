import coverage.pulling;
import khaoz.fullscreen;
import khaoz.shadowcaster;

struct CascadeDraw
{
    float4x4 LightMvp;
    float4x4 Model;
    float4 RenderOrigin;
    float4 DissolveParams;
};

[[vk::binding(0, 0)]] ConstantBuffer<CascadeDraw> VBlock;
[[vk::binding(0, 1)]] ByteAddressBuffer CoverageCurrent;
[[vk::binding(1, 1)]] ByteAddressBuffer CoverageStatic;
[[vk::binding(2, 1)]] ConstantBuffer<CoverageDrawParameters> CoverageDraw;
[[vk::binding(3, 1)]] ByteAddressBuffer CoveragePrevious;

struct CascadeInterpolants
{
    [[vk::location(0)]] float lightDepth : TEXCOORD0;
#ifdef KHAOZ_DISSOLVE
    [[vk::location(1)]] float3 noisePosition : TEXCOORD1;
    [[vk::location(2)]] float2 dissolve : TEXCOORD2;
    [[vk::location(3)]] float complement : TEXCOORD3;
#endif
};

struct CascadeVaryings
{
    [[vk::location(0)]] float lightDepth : TEXCOORD0;
#ifdef KHAOZ_DISSOLVE
    [[vk::location(1)]] float3 noisePosition : TEXCOORD1;
    [[vk::location(2)]] float2 dissolve : TEXCOORD2;
    [[vk::location(3)]] float complement : TEXCOORD3;
#endif
    float4 position : SV_Position;
};

[shader("vertex")]
CascadeVaryings vertexMain(uint vertexId : SV_VertexID)
{
    uint index = coverageIndex(CoverageStatic, CoverageDraw.Header.z, proceduralVertexIndex(vertexId));
    float4 local = float4(coveragePosition(CoverageCurrent, CoverageDraw.Header.x, index), 1.0);
    CascadeVaryings output;
    output.position = projectCascadeCaster(coverageTransform(VBlock.LightMvp, local), output.lightDepth);
#ifdef KHAOZ_DISSOLVE
    float4 world = coverageTransform(VBlock.Model, local);
    output.noisePosition = (world.xyz + VBlock.RenderOrigin.xyz) * VBlock.DissolveParams.x;
    output.dissolve = float2(VBlock.DissolveParams.y, 0.0);
    output.complement = VBlock.DissolveParams.z;
#endif
    return output;
}

[shader("fragment")]
float4 fragmentMain(CascadeInterpolants input) : SV_Target0
{
#ifdef KHAOZ_DISSOLVE
#ifdef KHAOZ_INVERTED
    const bool inverted = true;
#else
    const bool inverted = false;
#endif
    if (!survivesShadowDissolve(input.noisePosition, input.dissolve.x, input.complement, inverted))
    {
        discard;
        return float4(0.0);
    }
#endif
#ifdef KHAOZ_INVERTED
    // Keep TEXCOORD3 in the FXC signature through the alpha channel discarded by R32F.
    return writeCascadeDepth(input.lightDepth, 1.0 + input.complement * 1e-30);
#else
    return writeCascadeDepth(input.lightDepth);
#endif
}
