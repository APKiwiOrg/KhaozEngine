import khaoz.atmosphere;
import khaoz.dissolve;
import khaoz.foliage;
import khaoz.interiorcut;
import khaoz.litpacking;
import khaoz.lighting;
import khaoz.material;
import khaoz.motion;
import khaoz.sceneanchor;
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

[[vk::binding(0, 1)]] ConstantBuffer<FoliageFrame> Foliage;
#ifdef KHAOZ_MOTION
[[vk::binding(0, 2)]] ConstantBuffer<MotionFrameParameters> MotionFrame;
[[vk::binding(0, 3)]] ConstantBuffer<SceneAnchorParameters> SceneAnchor;
#else
[[vk::binding(0, 2)]] ConstantBuffer<SceneAnchorParameters> SceneAnchor;
#endif

struct FoliageVaryings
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

struct FoliageTargets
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
FoliageVaryings vertexMain(FoliageVertex input)
{
    float4x4 viewProjection = anchorViewProjection(U.ViewProj, SceneAnchor);
    float2 phaseOffset = SceneAnchor.Absolute.xz;
    FoliagePose pose = deformFoliage(input, Foliage, float3(0.0), phaseOffset, viewProjection, false);
    FoliageVaryings output;
    output.position = pose.rejected ? float4(2.0, 2.0, 2.0, 1.0) : mul(viewProjection, pose.world);
    output.normal = normalize(mul(pose.basis, input.normal));
    output.colour = input.colour;
    output.worldPos = pose.world.xyz + SceneAnchor.Relative.xyz;
    output.uv = input.uv;
    output.tint = float4(1.0);
    output.emissive = float4(0.0);
    output.specParams = float4(0.0, 32.0, input.parameters.w, 0.0);
    output.tangent = float4(mul(pose.basis, input.tangent.xyz), input.tangent.w);
    output.dynamicMask = 0.0;
    output.dissolve = float2(0.0);
    output.dissolveComplement = 0.0;
#ifdef KHAOZ_MOTION
    MotionFrameParameters motion = anchorMotionFrame(MotionFrame, SceneAnchor);
    FoliageClips clips = foliageClips(input, Foliage, motion, float3(0.0), phaseOffset, pose.world);
    output.currentClip = clips.current;
    output.previousClip = clips.previous;
#endif
    return output;
}

[shader("fragment")]
FoliageTargets fragmentMain(FoliageVaryings input)
{
    float3 normal = normalize(input.normal);
    LitMaterialSample material = sampleLitMaterial(input.uv, materialGradScale(U), Albedo, Samp, NormalMap,
        NormalSamp, RoughnessMap, RoughnessSamp, EmissiveMap, EmissiveSamp);
    // Explicit returns keep Metal from writing stale attachments after discard.
    FoliageTargets rejected = {};
    if (input.specParams.z > 0.0 && material.albedo.a < input.specParams.z)
    {
        discard;
        return rejected;
    }
    if (input.specParams.w > 0.5 && interiorCut(InteriorCut, U.InteriorCutWindow, U.InteriorCutHeights, input.worldPos))
    {
        discard;
        return rejected;
    }

    LitSurface surface = lightModelSurface(U, material, input.worldPos, input.position.xy, normal, input.tangent,
        input.colour.rgb, input.tint.rgb, input.specParams, PointLights, PointLightClusters, WaterVolumes,
        CausticMap, CausticSampler, ShadowMap, PointShadowMap, PointShadowTransientMap, ShadowSamp);
    float3 lit = surface.lit;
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
    lit += material.emissive * MaterialParams.MaterialEmissive.rgb;
    float3 transmission;
    lit = atmosphereFogKeyShadowed(U, Atmo, SkyView, SkySampler, ShadowMap, ShadowSamp,
        lit, input.worldPos, U.RenderOrigin.w > 0.5, transmission);

    FoliageTargets output;
    output.colour = float4(lit, 1.0);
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
