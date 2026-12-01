module "khaoz.watergeometry";

import khaoz.waterfft;
import khaoz.waterparameters;
import khaoz.watershore;
import khaoz.waterwaves;

public struct SurfaceVertex
{
    [[vk::location(0)]] public float3 position : TEXCOORD0;
};

public struct ClipmapVertex
{
    [[vk::location(0)]] public float3 position : TEXCOORD0;
    [[vk::location(1)]] public float2 coarse : TEXCOORD1;
    [[vk::location(2)]] public float cell : TEXCOORD2;
    [[vk::location(3)]] public float morph : TEXCOORD3;
};

public struct WaterVaryings
{
    [[vk::location(0)]] public float3 vWorldPos : TEXCOORD0;
    [[vk::location(1)]] public float2 vRefXz : TEXCOORD1;
    [[vk::location(2)]] public float2 vFocusRot : TEXCOORD2;
    public float4 position : SV_Position;
};

public float3 waterVertexTap(WaterParameters water, Texture2D<float4> bathy, SamplerState bathySampler,
    Texture2DArray<float4> ocean, SamplerState oceanSampler, float3 p, float bandCell, out float2 refXz, out float2 focusRot)
{
    // Keep sampling anchored in world space when the render origin changes.
    float2 worldXz = p.xz + water.RenderOrigin.xz;
    float depth = waterBathymetry(water, bathy, bathySampler, worldXz);
    float band = oceanSurfBand(water, depth);
    if (water.FftParams.x > 0.5)
        return p + waterFftDisplacement(water, ocean, oceanSampler,
            worldXz, bandCell, depth, band, refXz, focusRot);

    refXz = worldXz;
    focusRot = float2(1.0, 0.0);
    float3 offset, normal;
    float fold;
    gerstnerEvaluate(worldXz, water.WaveParams.w, water.SwellParams, water.SwellShape, offset, normal, fold);
    return p + offset;
}
