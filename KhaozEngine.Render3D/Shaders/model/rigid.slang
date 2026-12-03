import khaoz.atmosphere;
import khaoz.dissolve;
import khaoz.interiorcut;
import khaoz.litpacking;
import khaoz.lighting;
import khaoz.material;
import khaoz.motion;
import khaoz.shadowvisibility;

[[vk::binding(0, 0)]] ConstantBuffer<LitFrame> U;
[[vk::binding(1, 0)]] ByteAddressBuffer PointLights;
[[vk::binding(2, 0)]] ByteAddressBuffer PointLightClusters;
[[vk::binding(3, 0)]] Texture2D<float4> Albedo;
[[vk::binding(4, 0)]] Texture2D<float4> NormalMap;
[[vk::binding(5, 0)]] Texture2D<float4> RoughnessMap;
[[vk::binding(6, 0)]] SamplerState Samp;
[[vk::binding(7, 0)]] Texture2D<float4> ShadowMap;
[[vk::binding(8, 0)]] SamplerState ShadowSamp;
[[vk::binding(9, 0)]] Texture2D<float4> PointShadowMap;
[[vk::binding(10, 0)]] Texture2D<float4> PointShadowTransientMap;
[[vk::binding(11, 0)]] ConstantBuffer<AtmosphereParameters> Atmo;
[[vk::binding(12, 0)]] Texture2D<float4> SkyView;
[[vk::binding(13, 0)]] SamplerState SkySampler;
[[vk::binding(14, 0)]] Texture2D<float4> InteriorCut;
[[vk::binding(15, 0)]] ByteAddressBuffer WaterVolumes;
[[vk::binding(16, 0)]] Texture2D<float4> CausticMap;
[[vk::binding(17, 0)]] SamplerState CausticSampler;
[[vk::binding(18, 0)]] SamplerState NormalSamp;
[[vk::binding(19, 0)]] SamplerState RoughnessSamp;
[[vk::binding(20, 0)]] Texture2D<float4> EmissiveMap;
[[vk::binding(21, 0)]] SamplerState EmissiveSamp;
[[vk::binding(22, 0)]] ConstantBuffer<LitMaterialParameters> MaterialParams;

#ifdef KHAOZ_MOTION
[[vk::binding(0, 1)]] ConstantBuffer<MotionFrameParameters> MotionFrame;
#ifndef KHAOZ_CPU_SKINNED
[[vk::binding(1, 1)]] ByteAddressBuffer PreviousInstanceTransforms;
#endif
#endif

struct VertexInput
{
    [[vk::location(0)]] float3 position : TEXCOORD0;
    [[vk::location(1)]] float3 normal : TEXCOORD1;
    [[vk::location(2)]] float4 colour : TEXCOORD2;
    [[vk::location(3)]] float2 uv : TEXCOORD3;
    [[vk::location(4)]] float4 tangent : TEXCOORD4;
    [[vk::location(5)]] float4 model0 : TEXCOORD5;
    [[vk::location(6)]] float4 model1 : TEXCOORD6;
    [[vk::location(7)]] float4 model2 : TEXCOORD7;
    [[vk::location(8)]] float4 model3 : TEXCOORD8;
    [[vk::location(9)]] float4 tint : TEXCOORD9;
    [[vk::location(10)]] float4 emissive : TEXCOORD10;
    [[vk::location(11)]] float4 specParams : TEXCOORD11;
    [[vk::location(12)]] float dynamicMask : TEXCOORD12;
    [[vk::location(13)]] float2 dissolve : TEXCOORD13;
    [[vk::location(14)]] float dissolveComplement : TEXCOORD14;
#ifdef KHAOZ_CPU_SKINNED
    [[vk::location(15)]] float3 previousPosition : TEXCOORD15;
#elif defined(KHAOZ_MOTION)
    [[vk::location(15)]] float motionSlot : TEXCOORD15;
#endif
};

struct ModelVaryings
{
    [[vk::location(0)]] float3 normal : TEXCOORD0;
    [[vk::location(1)]] float4 colour : TEXCOORD1;
    [[vk::location(2)]] float3 worldPos : TEXCOORD2;
    [[vk::location(3)]] float2 uv : TEXCOORD3;
    [[vk::location(4)]] float4 tint : TEXCOORD4;
    [[vk::location(5)]] float4 emissive : TEXCOORD5;
    [[vk::location(6)]] float4 specParams : TEXCOORD6;
    [[vk::location(7)]] float4 tangent : TEXCOORD7;
    [[vk::location(8)]] float dynamicMask : TEXCOORD8;
    [[vk::location(9)]] float2 dissolve : TEXCOORD9;
    [[vk::location(10)]] float dissolveComplement : TEXCOORD10;
#ifdef KHAOZ_MOTION
    [[vk::location(11)]] float4 currentClip : TEXCOORD11;
    [[vk::location(12)]] float4 previousClip : TEXCOORD12;
#endif
    float4 position : SV_Position;
};

#ifndef KHAOZ_VISIBILITY_SLOT
#define KHAOZ_VISIBILITY_SLOT -1
#endif
#ifndef KHAOZ_AMBIENT_SLOT
#define KHAOZ_AMBIENT_SLOT -1
#endif

struct ModelTargets
{
    float4 colour : SV_Target0;
    float4 normal : SV_Target1;
    float4 depth : SV_Target2;
#ifdef KHAOZ_MOTION
    float4 motion : SV_Target3;
#endif
#if KHAOZ_VISIBILITY_SLOT == 3
    float visibility : SV_Target3;
#elif KHAOZ_VISIBILITY_SLOT == 4
    float visibility : SV_Target4;
#endif
#if KHAOZ_AMBIENT_SLOT == 3
    float4 ambient : SV_Target3;
#elif KHAOZ_AMBIENT_SLOT == 4
    float4 ambient : SV_Target4;
#elif KHAOZ_AMBIENT_SLOT == 5
    float4 ambient : SV_Target5;
#endif
};

[shader("vertex")]
ModelVaryings vertexMain(VertexInput input)
{
    float4x4 model = transpose(float4x4(input.model0, input.model1, input.model2, input.model3));
    float4 world = mul(model, float4(input.position, 1.0));
    float3 localNormal = input.normal;
    float4 localTangent = input.tangent;

    ModelVaryings output;
    output.position = mul(U.ViewProj, world);
    output.normal = normalize(mul((float3x3)model, localNormal));
    output.colour = input.colour;
    output.worldPos = world.xyz;
    output.uv = input.uv;
    output.tangent = float4(mul((float3x3)model, localTangent.xyz), localTangent.w);
    output.tint = input.tint;
    output.emissive = input.emissive;
    output.specParams = input.specParams;
    output.dynamicMask = input.dynamicMask;
    output.dissolve = input.dissolve;
    output.dissolveComplement = input.dissolveComplement;
#ifdef KHAOZ_MOTION
    output.currentClip = mul(MotionFrame.CurViewProj, world);
#ifdef KHAOZ_CPU_SKINNED
    float4 previousWorld = float4(input.previousPosition, 1.0);
#else
    int slot = int(input.motionSlot);
    float4 previousWorld = slot < 0 ? world
        : previousInstanceWorld(PreviousInstanceTransforms, uint(max(slot, 0)), float4(input.position, 1.0));
#endif
    output.previousClip = previousMotionClip(MotionFrame, output.currentClip, previousWorld);
#endif
    return output;
}

[shader("fragment")]
ModelTargets fragmentMain(ModelVaryings input)
{
    float3 normal = normalize(input.normal);
    LitMaterialSample material = sampleLitMaterial(input.uv, materialGradScale(U), Albedo, Samp, NormalMap,
        NormalSamp, RoughnessMap, RoughnessSamp, EmissiveMap, EmissiveSamp);
    ModelTargets rejected = {};
    if (input.specParams.z > 0.0 && material.albedo.a < input.specParams.z)
    {
        discard;
        return rejected;
    }
#ifndef KHAOZ_DISSOLVE
    if (input.specParams.w > 0.5 && interiorCut(InteriorCut, U.InteriorCutWindow, U.InteriorCutHeights, input.worldPos))
    {
        discard;
        return rejected;
    }
#endif

    LitSurface surface = lightModelSurface(U, material, input.worldPos, input.position.xy, normal, input.tangent,
        input.colour.rgb, input.tint.rgb, input.specParams, PointLights, PointLightClusters, WaterVolumes,
        CausticMap, CausticSampler, ShadowMap, PointShadowMap, PointShadowTransientMap, ShadowSamp);
    float3 lit = surface.lit;
#ifdef KHAOZ_DISSOLVE
    float threshold = saturate(input.dissolve.x);
    float mask = dissolveMask(input.worldPos + U.RenderOrigin.xyz);
    if (!survivesDissolve(mask, threshold, input.dissolveComplement))
    {
        discard;
        return rejected;
    }
    lit += input.emissive.rgb * dissolveEdge(mask, threshold, input.dissolve.y) * step(0.001, threshold);
#else
    if (input.dissolve.x > 0.0 || input.dissolveComplement > 0.5)
    {
        float threshold = saturate(input.dissolve.x);
        float mask = dissolveMask(input.worldPos + U.RenderOrigin.xyz);
        if (!survivesDissolve(mask, threshold, input.dissolveComplement))
        {
            discard;
            return rejected;
        }
        lit += input.emissive.rgb * dissolveEdge(mask, threshold, input.dissolve.y);
    }
    else
        lit += input.emissive.rgb;
#endif
    lit += material.emissive * MaterialParams.MaterialEmissive.rgb;
    float3 transmission;
    lit = atmosphereFogKeyShadowed(U, Atmo, SkyView, SkySampler, ShadowMap, ShadowSamp,
        lit, input.worldPos, U.RenderOrigin.w > 0.5, transmission);

    ModelTargets output;
    output.colour = float4(lit, 1.0);
#ifdef KHAOZ_DISSOLVE
    // Keep the shared interior-cut binding live on the dissolve route without cutting these fragments.
    uint cutWidth, cutHeight;
    InteriorCut.GetDimensions(cutWidth, cutHeight);
    output.colour.a += float(cutWidth) * 1e-30;
#endif
    output.normal = float4(normal * 0.5 + 0.5, 1.0 - clamp(input.dynamicMask, 0.0, 1.0));
    output.depth = float4(input.position.zzz, 1.0);
#ifdef KHAOZ_MOTION
    output.motion = modelMotion(input.currentClip, input.previousClip);
#endif
#if KHAOZ_VISIBILITY_SLOT > 0
    output.visibility = surface.keyVisibility;
#endif
#if KHAOZ_AMBIENT_SLOT > 0
    output.ambient = float4(surface.indirectDiffuse * transmission, 1.0);
#endif
    return output;
}
