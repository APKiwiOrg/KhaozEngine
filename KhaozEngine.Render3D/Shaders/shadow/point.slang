import khaoz.interiorcut;
import khaoz.litpacking;
import khaoz.shadowcaster;

struct PointFace
{
    float4x4 LightVp;
    float4 LightPosRadius;
    float4 Noise;
    float4 Near;
    float4 ExclusionMin;
    float4 ExclusionMax;
#if defined(KHAOZ_DISSOLVE) && !defined(KHAOZ_SKINNED)
    float4 InteriorCutWindow;
    float4 InteriorCutHeights;
#endif
};

[[vk::binding(0, 0)]] ConstantBuffer<PointFace> U;

#if defined(KHAOZ_SKINNED)
struct PointCaster
{
    float4x4 Model;
    float4 Dissolve;
};
[[vk::binding(0, 1)]] ConstantBuffer<PointCaster> Caster;
[[vk::binding(0, 2)]] ConstantBuffer<LitBonePalette> Palette;
#elif defined(KHAOZ_DISSOLVE)
[[vk::binding(0, 1)]] Texture2D<float4> InteriorCut;
[[vk::binding(1, 1)]] SamplerState Samp;
#endif

struct PointVaryings
{
    [[vk::location(0)]] float3 worldPosition : TEXCOORD0;
#if defined(KHAOZ_DISSOLVE)
    [[vk::location(1)]] float3 noisePosition : TEXCOORD1;
    [[vk::location(2)]] float2 dissolve : TEXCOORD2;
    [[vk::location(3)]] float complement : TEXCOORD3;
#if !defined(KHAOZ_SKINNED)
    [[vk::location(4)]] float4 cut : TEXCOORD4;
#endif
#endif
    float4 position : SV_Position;
};

[shader("vertex")]
#if defined(KHAOZ_SKINNED)
PointVaryings vertexMain(SkinnedShadowVertex input)
#else
PointVaryings vertexMain(RigidShadowVertex input)
#endif
{
    PointVaryings output;
#if defined(KHAOZ_SKINNED)
    float4 world = mul(Caster.Model, skinnedShadowLocal(input, Palette));
    world.x += skinnedShadowSink(input);
#else
    float4 world = rigidShadowWorld(input);
#endif
    output.worldPosition = world.xyz;
    output.position = mul(U.LightVp, world);
#if defined(KHAOZ_DISSOLVE)
    output.noisePosition = (world.xyz + U.Noise.yzw) * U.Noise.x;
#if defined(KHAOZ_SKINNED)
    output.dissolve = float2(Caster.Dissolve.x, 0.0);
    output.complement = Caster.Dissolve.y;
#else
    output.dissolve = input.dissolve;
    output.complement = input.complement;
    output.cut = float4(world.xyz, input.specParams.w);
#endif
#endif
    return output;
}

[shader("fragment")]
float4 fragmentMain(PointVaryings input) : SV_Target0
{
#if defined(KHAOZ_DISSOLVE)
#if !defined(KHAOZ_SKINNED)
    if (input.cut.w > 0.5 && interiorCut(InteriorCut, U.InteriorCutWindow, U.InteriorCutHeights, input.cut.xyz))
    {
        discard;
        return float4(0.0);
    }
#endif
#if defined(KHAOZ_INVERTED)
    if (!survivesShadowDissolve(input.noisePosition, input.dissolve.x, input.complement, true))
    {
        discard;
        return float4(0.0);
    }
#else
    if (!survivesShadowDissolve(input.noisePosition, input.dissolve.x, input.complement, false))
    {
        discard;
        return float4(0.0);
    }
#endif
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
#if defined(KHAOZ_INVERTED)
    // Keep TEXCOORD3 live ahead of any interior-cut input for FXC.
    return float4(distance, 0.0, 0.0, 1.0 + input.complement * 1e-30);
#else
    return float4(distance, 0.0, 0.0, 1.0);
#endif
}
