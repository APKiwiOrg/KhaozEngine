import khaoz.atmosphere;
import khaoz.foliage;
import khaoz.litpacking;
import khaoz.lighting;
import khaoz.material;
import khaoz.motion;
import khaoz.sceneanchor;
import khaoz.shadowvisibility;

[[vk::binding(0, 0)]] ConstantBuffer<LitFrame> U;
[[vk::binding(1, 0)]] ByteAddressBuffer PointLights;
[[vk::binding(2, 0)]] ByteAddressBuffer PointLightClusters;
[[vk::binding(3, 0)]] Texture2D<float4> ShadowMap;
[[vk::binding(4, 0)]] SamplerState ShadowSamp;
[[vk::binding(5, 0)]] Texture2D<float4> PointShadowMap;
[[vk::binding(6, 0)]] Texture2D<float4> PointShadowTransientMap;
[[vk::binding(7, 0)]] ConstantBuffer<AtmosphereParameters> Atmo;
[[vk::binding(8, 0)]] Texture2D<float4> SkyView;
[[vk::binding(9, 0)]] SamplerState SkySampler;
[[vk::binding(10, 0)]] ByteAddressBuffer WaterVolumes;
[[vk::binding(11, 0)]] Texture2D<float4> CausticMap;
[[vk::binding(12, 0)]] SamplerState CausticSampler;

[[vk::binding(0, 1)]] ConstantBuffer<FoliageFrame> Foliage;
#ifdef KHAOZ_MOTION
[[vk::binding(0, 2)]] ConstantBuffer<MotionFrameParameters> MotionFrame;
[[vk::binding(0, 3)]] ConstantBuffer<SceneAnchorParameters> SceneAnchor;
#else
[[vk::binding(0, 2)]] ConstantBuffer<SceneAnchorParameters> SceneAnchor;
#endif

struct FoliageVaryings
{
    [[vk::location(0)]] float4 normal : TEXCOORD0;
    [[vk::location(1)]] float4 colour : TEXCOORD1;
    [[vk::location(2)]] float3 worldPos : TEXCOORD2;
#ifdef KHAOZ_MOTION
    [[vk::location(3)]] float4 currentClip : TEXCOORD3;
    [[vk::location(4)]] float4 previousClip : TEXCOORD4;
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
    // The unused lane keeps UV and tangent live in the vertex signature for FXC.
    output.normal = float4(normalize(mul(pose.basis, input.normal)),
        dot(input.uv, float2(1.0)) + dot(input.tangent, float4(1.0)));
    output.colour = input.colour;
    output.worldPos = pose.world.xyz + SceneAnchor.Relative.xyz;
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
    float3 normal = normalize(input.normal.xyz);
    LitMaterialSample material;
    material.albedo = float4(1.0);
    material.normal = float3(0.0);
    material.roughness = 0.0;
    material.emissive = float3(0.0);
    LitSurface surface = lightModelSurface(U, material, input.worldPos, input.position.xy, normal, float4(0.0),
        input.colour.rgb, float3(1.0), float4(0.0, 32.0, 0.0, 0.0), PointLights, PointLightClusters, WaterVolumes,
        CausticMap, CausticSampler, ShadowMap, PointShadowMap, PointShadowTransientMap, ShadowSamp);
    float3 transmission;
    float3 lit = atmosphereFogKeyShadowed(U, Atmo, SkyView, SkySampler, ShadowMap, ShadowSamp,
        surface.lit, input.worldPos, U.RenderOrigin.w > 0.5, transmission);

    FoliageTargets output;
    output.colour = float4(lit, 1.0);
    output.normal = float4(normal * 0.5 + 0.5, 1.0);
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
