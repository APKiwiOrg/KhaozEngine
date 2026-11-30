import khaoz.atmosphere;
import khaoz.ground;
import khaoz.litpacking;
import khaoz.motion;

#include "targets.slang"

static const int TileMaterialCount = 64;

struct TileGroundParameters
{
    float4 TintTiling[TileMaterialCount];
    float4 Misc;
    float4 Triplanar;
    float4 SteepBand[TileMaterialCount];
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

[[vk::binding(0, 1)]] ConstantBuffer<TileGroundParameters> TileGroundParams;
[[vk::binding(1, 1)]] Texture2DArray<float4> AlbedoArray;
[[vk::binding(2, 1)]] SamplerState Samp;
[[vk::binding(3, 1)]] Texture2D<float4> ShadowMap;
[[vk::binding(4, 1)]] SamplerState ShadowSamp;
[[vk::binding(5, 1)]] Texture2D<float4> PointShadowMap;
[[vk::binding(6, 1)]] Texture2D<float4> PointShadowTransientMap;

#ifdef KHAOZ_MOTION
[[vk::binding(0, 2)]] ConstantBuffer<MotionFrameParameters> MotionFrame;
#endif

struct TileGroundVaryings
{
    [[vk::location(0)]] float3 worldPos : TEXCOORD0;
    [[vk::location(1)]] float3 normal : TEXCOORD1;
    [[vk::location(2)]] float4 weights : TEXCOORD2;
    [[vk::location(3)]] nointerpolation float4 slots : TEXCOORD3;
    // Full-width carriers prevent FXC from packing later scalars into earlier float3 registers.
    [[vk::location(4)]] float4 jitter : TEXCOORD4;
    [[vk::location(5)]] float4 tint : TEXCOORD5;
    [[vk::location(6)]] float4 emissive : TEXCOORD6;
    [[vk::location(7)]] nointerpolation float4 overlaySlot : TEXCOORD7;
#ifdef KHAOZ_MOTION
    [[vk::location(8)]] float4 currentClip : TEXCOORD8;
    [[vk::location(9)]] float4 previousClip : TEXCOORD9;
#endif
    float4 position : SV_Position;
};

[shader("vertex")]
TileGroundVaryings vertexMain(GroundVertex input)
{
    float4x4 model = transpose(float4x4(input.model0, input.model1, input.model2, input.model3));
    float4 world = mul(model, float4(input.position, 1.0));
    TileGroundVaryings output;
    output.worldPos = world.xyz;
    output.normal = normalize(mul((float3x3)model, input.normal));
    output.weights = input.weights;
    output.slots = float4(input.uv, input.tangent.xy);
    output.jitter = float4(input.tangent.z, 0.0, 0.0, 0.0);
    output.tint = input.tint;
    output.emissive = input.emissive;
    output.overlaySlot = float4(input.tangent.w, 0.0, 0.0, 0.0);
#ifdef KHAOZ_MOTION
    output.currentClip = mul(MotionFrame.CurViewProj, world);
    output.previousClip = previousMotionClip(MotionFrame, output.currentClip, world);
#endif
    output.position = mul(U.ViewProj, world);
    return output;
}

float3 sampleTile(int slot, float2 uv, float2 dx, float2 dy)
{
    return AlbedoArray.SampleGrad(Samp, float3(uv, float(slot)), dx, dy).rgb;
}

float3 sampleTileMaterial(int slot, GroundProjection projection, float3 blend, bool triplanar)
{
    float4 tintTiling = TileGroundParams.TintTiling[slot];
    float3 p = projection.absolutePosition * tintTiling.w;
    float3 dx = projection.dx * tintTiling.w;
    float3 dy = projection.dy * tintTiling.w;
    float3 colour = float3(0.0);
    if (!triplanar)
        colour = sampleTile(slot, p.xz, dx.xz, dy.xz);
    else
    {
        if (blend.y > 0.0)
            colour += blend.y * sampleTile(slot, p.xz, dx.xz, dy.xz);
        // Side projections run their texture V down world Y so layers stay upright on cliffs.
        if (blend.x > 0.0)
            colour += blend.x * sampleTile(slot, float2(p.z, -p.y), float2(dx.z, -dx.y), float2(dy.z, -dy.y));
        if (blend.z > 0.0)
            colour += blend.z * sampleTile(slot, float2(p.x, -p.y), float2(dx.x, -dx.y), float2(dy.x, -dy.y));
    }
    return colour * tintTiling.xyz;
}

float3 sampleTileWithCompanion(int slot, int maxSlot, float ny, GroundProjection projection, float3 blend, bool triplanar)
{
    float3 colour = sampleTileMaterial(slot, projection, blend, triplanar);
    float4 band = TileGroundParams.SteepBand[slot];
    if (band.x > 0.5)
    {
        float weight = 1.0 - smoothstep(band.y, band.z, ny);
        if (weight > 0.0)
            colour = lerp(colour,
                sampleTileMaterial(clamp(int(band.x - 0.5), 0, maxSlot), projection, blend, triplanar), weight);
    }
    return colour;
}

[shader("fragment")]
GroundTargets fragmentMain(TileGroundVaryings input)
{
    GroundProjection projection = groundProjection(U, input.worldPos);
    float3 normal = normalize(input.normal);

    float4 corners = input.weights;
    float sum = corners.x + corners.y + corners.z + corners.w;
    float overlaySlot = input.overlaySlot.x;
    bool overlay = overlaySlot > 0.5;
    float overlayWeight = overlay ? saturate(1.0 - sum) : 0.0;
    if (overlay) sum = max(1.0, sum);
    corners = sum > 1e-5 ? corners / sum : float4(1.0, 0.0, 0.0, 0.0);
    float weights[5] = { corners.x, corners.y, corners.z, corners.w, overlayWeight };
    int maxSlot = min(TileMaterialCount - 1, max(0, int(TileGroundParams.Misc.y + 0.5) - 1));
    int4 cornerSlots = clamp(int4(input.slots + 0.5), 0, maxSlot);
    int slots[5] = { cornerSlots.x, cornerSlots.y, cornerSlots.z, cornerSlots.w,
        clamp(int(overlaySlot - 0.5), 0, maxSlot) };

    float ny = abs(normal.y);
    float4 triplanarParams = TileGroundParams.Triplanar;
    float fade = 1.0 - smoothstep(triplanarParams.y, triplanarParams.x, ny);
    bool triplanar = fade > 0.0;
    float3 blend = float3(0.0, 1.0, 0.0);
    if (triplanar)
    {
        float3 axes = triplanarWeights(normal, triplanarParams.z);
        blend = float3(axes.x * fade, lerp(1.0, axes.y, fade), axes.z * fade);
        if (blend.x <= 0.001) blend.x = 0.0;
        if (blend.y <= 0.001) blend.y = 0.0;
        if (blend.z <= 0.001) blend.z = 0.0;
        blend /= blend.x + blend.y + blend.z;
    }

    float3 albedo = float3(0.0);
#ifndef KHAOZ_GROUND_UNCACHED
    // Cache the complete tap. Combining same-slot weights would change the accumulation's rounding.
    float3 materialSamples[5] = { 0, 0, 0, 0, 0 };
#endif
    for (int layer = 0; layer < 5; layer++)
    {
        float weight = weights[layer];
        if (weight <= 0.001) continue;
        int slot = slots[layer];
#ifdef KHAOZ_GROUND_UNCACHED
        float3 colour = sampleTileWithCompanion(slot, maxSlot, ny, projection, blend, triplanar);
#else
        int reuse = -1;
        for (int previous = 0; previous < layer; previous++)
        {
            if (weights[previous] > 0.001 && slots[previous] == slot)
            {
                reuse = previous;
                break;
            }
        }
        float3 colour;
        if (reuse >= 0)
            colour = materialSamples[reuse];
        else
            colour = sampleTileWithCompanion(slot, maxSlot, ny, projection, blend, triplanar);
        materialSamples[layer] = colour;
#endif
        albedo += weight * colour;
    }
    albedo *= input.jitter.x * input.tint.rgb;

    float visibility;
    float3 ambient;
    float3 lit = lightGround(U, Atmo, input.worldPos, input.position.xy, normal, normal, albedo,
        input.emissive.rgb, TileGroundParams.Misc.x, 28.0, PointLights, PointLightClusters, WaterVolumes, CausticMap,
        CausticSampler, ShadowMap, PointShadowMap, PointShadowTransientMap, ShadowSamp, SkyView, SkySampler,
        visibility, ambient);
    GroundTargets output;
    output.colour = float4(lit, 1.0);
    output.normal = float4(normal * 0.5 + 0.5, 1.0);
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
