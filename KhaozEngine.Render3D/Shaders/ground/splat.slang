import khaoz.atmosphere;
import khaoz.ground;
import khaoz.litpacking;
import khaoz.motion;

#include "targets.slang"

static const int SplatLayerCount = 5;

struct SplatParameters
{
    float4 TintTiling[SplatLayerCount];
    float4 Roughness;
    float4 Misc;
};

[[vk::binding(0, 0)]] ConstantBuffer<LitFrame> U;
[[vk::binding(1, 0)]] ByteAddressBuffer PointLights;
[[vk::binding(2, 0)]] ByteAddressBuffer PointLightClusters;
[[vk::binding(3, 0)]] ConstantBuffer<AtmosphereParameters> Atmo;
[[vk::binding(4, 0)]] Texture2D<float4> SkyView;
[[vk::binding(5, 0)]] SamplerState SkySampler;
[[vk::binding(6, 0)]] ByteAddressBuffer WaterVolumes;
[[vk::binding(7, 0)]] Texture2D<float4> CausticMap;
[[vk::binding(8, 0)]] SamplerState CausticSampler;

[[vk::binding(0, 1)]] ConstantBuffer<SplatParameters> SplatParams;
[[vk::binding(1, 1)]] Texture2DArray<float4> AlbedoArray;
[[vk::binding(2, 1)]] Texture2DArray<float4> NormalArray;
[[vk::binding(3, 1)]] SamplerState Samp;
[[vk::binding(4, 1)]] Texture2D<float4> ShadowMap;
[[vk::binding(5, 1)]] SamplerState ShadowSamp;
[[vk::binding(6, 1)]] Texture2D<float4> PointShadowMap;
[[vk::binding(7, 1)]] Texture2D<float4> PointShadowTransientMap;

#ifdef KHAOZ_MOTION
[[vk::binding(0, 2)]] ConstantBuffer<MotionFrameParameters> MotionFrame;
#endif

struct SplatVaryings
{
    [[vk::location(0)]] float3 normal : TEXCOORD0;
    [[vk::location(1)]] float4 weights : TEXCOORD1;
    [[vk::location(2)]] float3 worldPos : TEXCOORD2;
    [[vk::location(3)]] float4 tint : TEXCOORD3;
    [[vk::location(4)]] float4 emissive : TEXCOORD4;
#ifdef KHAOZ_MOTION
    [[vk::location(5)]] float4 currentClip : TEXCOORD5;
    [[vk::location(6)]] float4 previousClip : TEXCOORD6;
#endif
    float4 position : SV_Position;
};

[shader("vertex")]
SplatVaryings vertexMain(GroundVertex input)
{
    float4x4 model = transpose(float4x4(input.model0, input.model1, input.model2, input.model3));
    float4 world = mul(model, float4(input.position, 1.0));
    SplatVaryings output;
    output.normal = normalize(mul((float3x3)model, input.normal));
    output.weights = input.weights;
    output.worldPos = world.xyz;
    output.tint = input.tint;
    output.emissive = input.emissive;
    // FXC must retain the intervening vertex inputs to keep TEXCOORD0 through TEXCOORD10 contiguous.
    output.emissive.w += (input.uv.x + input.tangent.x) * 1e-30;
#ifdef KHAOZ_MOTION
    output.currentClip = mul(MotionFrame.CurViewProj, world);
    output.previousClip = previousMotionClip(MotionFrame, output.currentClip, world);
#endif
    output.position = mul(U.ViewProj, world);
    return output;
}

float3 sampleSplatAlbedo(float3 position, float3 dx, float3 dy, float layer, float3 blend)
{
    float3 x = AlbedoArray.SampleGrad(Samp, float3(position.yz, layer), dx.yz, dy.yz).rgb;
    float3 y = AlbedoArray.SampleGrad(Samp, float3(position.xz, layer), dx.xz, dy.xz).rgb;
    float3 z = AlbedoArray.SampleGrad(Samp, float3(position.xy, layer), dx.xy, dy.xy).rgb;
    return x * blend.x + y * blend.y + z * blend.z;
}

float3 sampleSplatNormal(float3 position, float3 dx, float3 dy, float layer, float3 blend, float3 normal)
{
    float3 x = NormalArray.SampleGrad(Samp, float3(position.yz, layer), dx.yz, dy.yz).xyz * 2.0 - 1.0;
    float3 y = NormalArray.SampleGrad(Samp, float3(position.xz, layer), dx.xz, dy.xz).xyz * 2.0 - 1.0;
    float3 z = NormalArray.SampleGrad(Samp, float3(position.xy, layer), dx.xy, dy.xy).xyz * 2.0 - 1.0;
    x = float3(x.xy + normal.zy, abs(x.z) * normal.x);
    y = float3(y.xy + normal.xz, abs(y.z) * normal.y);
    z = float3(z.xy + normal.xy, abs(z.z) * normal.z);
    return normalize(x.zyx * blend.x + y.xzy * blend.y + z.xyz * blend.z);
}

[shader("fragment")]
GroundTargets fragmentMain(SplatVaryings input)
{
    GroundProjection projection = groundProjection(U, input.worldPos);
    float3 geometricNormal = normalize(input.normal);
    float4 packed = input.weights;
    float sum = packed.x + packed.y + packed.z + packed.w;
    float snow = saturate(1.0 - sum);
    sum += snow;
    if (sum > 1e-5)
    {
        packed /= sum;
        snow /= sum;
    }
    else
    {
        packed = float4(1.0, 0.0, 0.0, 0.0);
        snow = 0.0;
    }
    float weights[SplatLayerCount] = { packed.x, packed.y, packed.z, packed.w, snow };
    float4 rough = SplatParams.Roughness;
    float4 misc = SplatParams.Misc;
    float roughness[SplatLayerCount] = { rough.x, rough.y, rough.z, rough.w, misc.x };
    float3 blend = int(misc.z + 0.5) == 1 ? float3(0.0, 1.0, 0.0)
        : triplanarWeights(geometricNormal, max(misc.y, 0.001));

    float3 albedo = float3(0.0);
    float3 normalSum = float3(0.0);
    float blendedRoughness = 0.0;
    for (int layer = 0; layer < SplatLayerCount; layer++)
    {
        float weight = weights[layer];
        if (weight <= 0.001) continue;
        float4 tintTiling = SplatParams.TintTiling[layer];
        float3 position = projection.absolutePosition * tintTiling.w;
        float3 dx = projection.dx * tintTiling.w;
        float3 dy = projection.dy * tintTiling.w;
        albedo += weight * sampleSplatAlbedo(position, dx, dy, float(layer), blend) * tintTiling.xyz;
        normalSum += weight * sampleSplatNormal(position, dx, dy, float(layer), blend, geometricNormal);
        blendedRoughness += weight * roughness[layer];
    }
    albedo *= input.tint.rgb;
    float3 normal = dot(normalSum, normalSum) > 1e-8 ? normalize(normalSum) : geometricNormal;
    float specStrength = misc.w * (1.0 - blendedRoughness);
    float specExp = max(lerp(48.0, 8.0, blendedRoughness), 1.0);

    float visibility;
    float3 ambient;
    float3 lit = lightGround(U, Atmo, input.worldPos, input.position.xy, geometricNormal, normal, albedo,
        input.emissive.rgb, specStrength, specExp, PointLights, PointLightClusters, WaterVolumes, CausticMap,
        CausticSampler, ShadowMap, PointShadowMap, PointShadowTransientMap, ShadowSamp, SkyView, SkySampler,
        visibility, ambient);
    GroundTargets output;
    output.colour = float4(lit, 1.0);
    output.normal = float4(geometricNormal * 0.5 + 0.5, 1.0);
    output.depth = float4(input.position.zzz, 1.0);
#ifdef KHAOZ_MOTION
    output.motion = modelMotion(input.currentClip, input.previousClip);
#endif
#if KHAOZ_VISIBILITY_SLOT > 0
    output.visibility = visibility;
#endif
#if KHAOZ_AMBIENT_SLOT > 0
    output.ambient = float4(ambient, 1.0);
#endif
    return output;
}
