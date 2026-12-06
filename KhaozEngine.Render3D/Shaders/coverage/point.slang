import coverage.pulling;
import khaoz.fullscreen;
import khaoz.shadowcaster;

struct PointFace
{
    float4x4 LightVp;
    float4 LightPosRadius;
    float4 Noise;
    float4 Near;
    float4 ExclusionMin;
    float4 ExclusionMax;
};

struct PointCaster
{
    float4x4 Model;
    float4 Dissolve;
};

[[vk::binding(0, 0)]] ConstantBuffer<PointFace> U;
[[vk::binding(0, 1)]] ConstantBuffer<PointCaster> Caster;
[[vk::binding(0, 2)]] ByteAddressBuffer CoverageCurrent;
[[vk::binding(1, 2)]] ByteAddressBuffer CoverageStatic;
[[vk::binding(2, 2)]] ConstantBuffer<CoverageDrawParameters> CoverageDraw;
[[vk::binding(3, 2)]] ByteAddressBuffer CoveragePrevious;

struct PointInterpolants
{
    [[vk::location(0)]] float3 worldPosition : TEXCOORD0;
#ifdef KHAOZ_DISSOLVE
    [[vk::location(1)]] float3 noisePosition : TEXCOORD1;
    [[vk::location(2)]] float2 dissolve : TEXCOORD2;
    [[vk::location(3)]] float complement : TEXCOORD3;
#endif
};

struct PointVaryings
{
    [[vk::location(0)]] float3 worldPosition : TEXCOORD0;
#ifdef KHAOZ_DISSOLVE
    [[vk::location(1)]] float3 noisePosition : TEXCOORD1;
    [[vk::location(2)]] float2 dissolve : TEXCOORD2;
    [[vk::location(3)]] float complement : TEXCOORD3;
#endif
    float4 position : SV_Position;
};

[shader("vertex")]
PointVaryings vertexMain(uint vertexId : SV_VertexID)
{
    uint index = coverageIndex(CoverageStatic, CoverageDraw.Header.z, proceduralVertexIndex(vertexId));
    float4 local = float4(coveragePosition(CoverageCurrent, CoverageDraw.Header.x, index), 1.0);
    float4 world = coverageTransform(Caster.Model, local);

    PointVaryings output;
    output.position = coverageTransform(U.LightVp, world);
    output.worldPosition = world.xyz;
#ifdef KHAOZ_DISSOLVE
    output.noisePosition = (world.xyz + U.Noise.yzw) * U.Noise.x;
    output.dissolve = float2(Caster.Dissolve.x, 0.0);
    output.complement = Caster.Dissolve.y;
#endif
    return output;
}

[shader("fragment")]
float4 fragmentMain(PointInterpolants input) : SV_Target0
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
    float toLight = length(input.worldPosition - U.LightPosRadius.xyz);
    if (toLight < U.Near.x)
    {
        discard;
        return float4(0.0);
    }
    if (all(input.worldPosition >= U.ExclusionMin.xyz) && all(input.worldPosition <= U.ExclusionMax.xyz))
    {
        discard;
        return float4(0.0);
    }

    float distance = saturate(toLight / max(U.LightPosRadius.w, 1e-4));
#ifdef KHAOZ_INVERTED
    // Keep TEXCOORD3 in the FXC signature through the alpha channel discarded by R32F.
    return float4(distance, 0.0, 0.0, 1.0 + input.complement * 1e-30);
#else
    return float4(distance, 0.0, 0.0, 1.0);
#endif
}
