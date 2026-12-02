import khaoz.atmosphere;
import khaoz.dissolve;
import khaoz.litpacking;
import khaoz.lighting;
import khaoz.material;
import khaoz.motion;
import khaoz.shadowvisibility;

[[vk::binding(0, 0)]] ConstantBuffer<LitFrame> U;
[[vk::binding(1, 0)]] ByteAddressBuffer PointLights;
[[vk::binding(2, 0)]] ByteAddressBuffer PointLightClusters;
[[vk::binding(3, 0)]] ConstantBuffer<LitSkinnedDraw> VBlock;
[[vk::binding(4, 0)]] ConstantBuffer<AtmosphereParameters> Atmo;
[[vk::binding(5, 0)]] Texture2D<float4> SkyView;
[[vk::binding(6, 0)]] SamplerState SkySampler;
[[vk::binding(7, 0)]] ByteAddressBuffer WaterVolumes;
[[vk::binding(8, 0)]] Texture2D<float4> CausticMap;
[[vk::binding(9, 0)]] SamplerState CausticSampler;
[[vk::binding(0, 1)]] Texture2D<float4> Albedo;
[[vk::binding(1, 1)]] Texture2D<float4> NormalMap;
[[vk::binding(2, 1)]] Texture2D<float4> RoughnessMap;
[[vk::binding(3, 1)]] SamplerState Samp;
[[vk::binding(4, 1)]] Texture2D<float4> ShadowMap;
[[vk::binding(5, 1)]] SamplerState ShadowSamp;
[[vk::binding(6, 1)]] Texture2D<float4> PointShadowMap;
[[vk::binding(7, 1)]] Texture2D<float4> PointShadowTransientMap;
[[vk::binding(8, 1)]] SamplerState NormalSamp;
[[vk::binding(9, 1)]] SamplerState RoughnessSamp;
[[vk::binding(10, 1)]] Texture2D<float4> EmissiveMap;
[[vk::binding(11, 1)]] SamplerState EmissiveSamp;
[[vk::binding(12, 1)]] ConstantBuffer<LitMaterialParameters> MaterialParams;
[[vk::binding(0, 2)]] ConstantBuffer<LitBonePalette> Palette;

#ifdef KHAOZ_MOTION
[[vk::binding(0, 3)]] ConstantBuffer<MotionFrameParameters> MotionFrame;
[[vk::binding(1, 3)]] ConstantBuffer<LitPreviousBonePalette> PrevPalette;
#endif

struct VertexInput
{
    [[vk::location(0)]] float3 position : TEXCOORD0;
    [[vk::location(1)]] float3 normal : TEXCOORD1;
    [[vk::location(2)]] float4 colour : TEXCOORD2;
    [[vk::location(3)]] float2 uv : TEXCOORD3;
    [[vk::location(4)]] float4 boneIndices : TEXCOORD4;
    [[vk::location(5)]] float4 boneWeights : TEXCOORD5;
    [[vk::location(6)]] float4 tangent : TEXCOORD6;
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
    [[vk::location(9)]] float3 dissolve : TEXCOORD9;
#ifdef KHAOZ_MOTION
    [[vk::location(10)]] float4 currentClip : TEXCOORD10;
    [[vk::location(11)]] float4 previousClip : TEXCOORD11;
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
    float4x4 skin = blendSkinMatrix(Palette, input.boneIndices, input.boneWeights);
    float4 localPos = mul(skin, float4(input.position, 1.0));
    float3 localNormal = mul((float3x3)skin, input.normal);
    float normalLength = length(localNormal);
    localNormal = normalLength > 1e-8 ? localNormal / normalLength : input.normal;
    float4 localTangent = float4(0.0);
    if (dot(input.tangent.xyz, input.tangent.xyz) > 1e-12)
    {
        float3 tangent = mul((float3x3)skin, input.tangent.xyz);
        float tangentLength = length(tangent);
        tangent = tangentLength > 1e-8 ? tangent / tangentLength : input.tangent.xyz;
        localTangent = float4(tangent, input.tangent.w);
    }

    float4x4 model = VBlock.Model;
    float4 world = mul(model, localPos);
    float4x4 packed = transpose(VBlock.P);

    ModelVaryings output;
    output.position = mul(U.ViewProj, world);
    output.normal = normalize(mul((float3x3)model, localNormal));
    output.colour = input.colour;
    output.worldPos = world.xyz;
    output.uv = input.uv;
    output.tangent = float4(mul((float3x3)model, localTangent.xyz), localTangent.w);
    output.tint = packed[0];
    output.emissive = packed[1];
    output.specParams = packed[2];
    output.dynamicMask = packed[3].x;
    output.dissolve = packed[3].zwy;
#ifdef KHAOZ_MOTION
    output.currentClip = mul(MotionFrame.CurViewProj, world);
    float4 previousWorld = previousSkinnedWorld(PrevPalette, input.position, input.boneIndices, input.boneWeights);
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

    LitSurface surface = lightModelSurface(U, material, input.worldPos, input.position.xy, normal, input.tangent,
        input.colour.rgb, input.tint.rgb, input.specParams, PointLights, PointLightClusters, WaterVolumes,
        CausticMap, CausticSampler, ShadowMap, PointShadowMap, PointShadowTransientMap, ShadowSamp);
    float3 lit = surface.lit;
#ifdef KHAOZ_DISSOLVE
    float threshold = saturate(input.dissolve.x);
    float mask = dissolveMask(input.worldPos + U.RenderOrigin.xyz);
    if (!survivesDissolve(mask, threshold, input.dissolve.z))
    {
        discard;
        return rejected;
    }
    lit += input.emissive.rgb * dissolveEdge(mask, threshold, input.dissolve.y) * step(0.001, threshold);
#else
    lit += input.emissive.rgb;
#endif
    lit += material.emissive * MaterialParams.MaterialEmissive.rgb;
    float3 transmission;
    lit = atmosphereFogKeyShadowed(U, Atmo, SkyView, SkySampler, ShadowMap, ShadowSamp,
        lit, input.worldPos, U.RenderOrigin.w > 0.5, transmission);

    ModelTargets output;
    output.colour = float4(lit, 1.0);
    output.normal = float4(normal * 0.5 + 0.5, 1.0 - clamp(input.dynamicMask, 0.0, 1.0));
    output.depth = float4(input.position.zzz, 1.0);
#ifdef KHAOZ_MOTION
    output.motion = modelMotion(input.currentClip, input.previousClip);
#ifndef KHAOZ_DISSOLVE
    // Keep TEXCOORD9 live for FXC linkage through the alpha channel discarded by RG16F.
    output.motion.w += input.dissolve.x * 1e-30;
#endif
#endif
#if KHAOZ_VISIBILITY_SLOT > 0
    output.visibility = surface.keyVisibility;
#endif
#if KHAOZ_AMBIENT_SLOT > 0
    output.ambient = float4(surface.indirectDiffuse * transmission, 1.0);
#endif
    return output;
}
