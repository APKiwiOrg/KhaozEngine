import khaoz.atmosphere;
import khaoz.watercolumn;
import khaoz.waterfragment;
import khaoz.watergeometry;
import khaoz.wateroptics;
import khaoz.waterparameters;
import khaoz.wateropticstriangles;

[[vk::binding(0, 0)]] Texture2D<float4> BathyTex;
[[vk::binding(1, 0)]] SamplerState BathySamp;
[[vk::binding(2, 0)]] Texture2DArray<float4> OceanMap;
[[vk::binding(3, 0)]] SamplerState OceanSamp;
// Texel loads keep the depth, optics and copied-colour reads exact. The sampler slots preserve the surface ABI.
[[vk::binding(4, 0)]] Texture2D<float4> DepthTex;
[[vk::binding(5, 0)]] SamplerState Samp;
[[vk::binding(6, 0)]] ConstantBuffer<WaterParameters> Water;
[[vk::binding(7, 0)]] ConstantBuffer<AtmosphereParameters> Atmosphere;
[[vk::binding(8, 0)]] Texture2D<float4> AtmoSkyView;
[[vk::binding(9, 0)]] SamplerState AtmoSkySampler;
[[vk::binding(10, 0)]] Texture2D<float4> OpticsTex;
[[vk::binding(11, 0)]] SamplerState OpticsSamp;
[[vk::binding(12, 0)]] Texture2D<float4> ColumnShadowAtlas;
[[vk::binding(13, 0)]] SamplerState ColumnShadowSampler;
[[vk::binding(14, 0)]] ConstantBuffer<WaterColumnFrame> WaterLitFrame;
[[vk::binding(15, 0)]] Texture2D<float4> ColumnSceneColor;
[[vk::binding(16, 0)]] SamplerState ColumnColorSampler;

[shader("vertex")]
WaterVaryings surfaceVertex(SurfaceVertex input)
{
    WaterVaryings o;
    o.vWorldPos = waterVertexTap(Water, BathyTex, BathySamp, OceanMap, OceanSamp, input.position, 0.0, o.vRefXz, o.vFocusRot);
    o.position = mul(Water.ViewProj, float4(o.vWorldPos, 1.0));
    return o;
}

[shader("vertex")]
WaterVaryings clipmapVertex(ClipmapVertex input)
{
    // Fully morphed vertices lie on the straight segment drawn by the two coarse neighbours.
    float3 weights = dot(input.coarse, input.coarse) > 0.0
        ? float3(1.0 - input.morph, 0.5 * input.morph, 0.5 * input.morph)
        : float3(1.0, 0.0, 0.0);
    WaterVaryings o;
    o.vWorldPos = float3(0.0);
    o.vRefXz = float2(0.0);
    o.vFocusRot = float2(0.0);
    for (int tap = 0; tap < 3; tap++)
    {
        float weight = tap == 0 ? weights.x : (tap == 1 ? weights.y : weights.z);
        if (weight <= 0.0) continue;
        float2 xz = input.position.xz + (tap == 0 ? float2(0.0) : (tap == 1 ? -input.coarse : input.coarse));
        float2 refXz, focusRot;
        float3 p = waterVertexTap(Water, BathyTex, BathySamp, OceanMap, OceanSamp, float3(xz.x, input.position.y, xz.y), input.cell, refXz, focusRot);
        o.vWorldPos += p * weight;
        o.vRefXz += refXz * weight;
        o.vFocusRot += focusRot * weight;
    }
    // Matrix-by-vector evaluation on Metal keeps the rasterized edges aligned with the legacy triangle route.
    o.position = mul(float4(o.vWorldPos, 1.0), transpose(Water.ViewProj));
    return o;
}


bool trySurfaceOutput(WaterFragmentInputs data, float bedDepth, WaterSurfaceFrame frame, out float4 surface)
{
    WaterSurfaceLighting lighting = waterSurfaceLighting(Water, BathyTex, BathySamp, data, bedDepth, frame);
    if (Water.ColumnExtinction.w > 0.5)
    {
        surface = waterColumnOutput(Water, WaterLitFrame, Atmosphere, AtmoSkyView, AtmoSkySampler,
            ColumnShadowAtlas, ColumnShadowSampler, ColumnSceneColor, data, lighting);
        return true;
    }
    return tryWaterSurfaceOutput(Water, Atmosphere, AtmoSkyView, AtmoSkySampler, data.world, bedDepth, lighting, surface);
}

[shader("fragment")]
float4 surfaceFragment(WaterVaryings input) : SV_Target0
{
    WaterFragmentInputs data = prepareWaterFragment(Water, BathyTex, BathySamp, OceanMap, OceanSamp, DepthTex, input);
    float bedDepth = opticalBedDepth(Water, OpticsTex, data.world, data.legacyDepth);
    WaterSurfaceFrame frame = prepareWaterSurfaceFrame(Water, Atmosphere, AtmoSkyView, AtmoSkySampler, data);
    float4 surface;
    if (!trySurfaceOutput(data, bedDepth, frame, surface))
    {
        discard;
        return float4(0.0);
    }
    return surface;
}

[shader("fragment")]
float4 triangleFragment(WaterVaryings input) : SV_Target0
{
    WaterFragmentInputs data = prepareWaterFragment(Water, BathyTex, BathySamp, OceanMap, OceanSamp, DepthTex, input);
    WaterSurfaceFrame frame = prepareWaterSurfaceFrame(Water, Atmosphere, AtmoSkyView, AtmoSkySampler, data);
    if (isnan(data.groundDepth))
    {
        discard;
        return float4(0.0);
    }

    float bedDepth;
    if (!tryTriangleOpticalBedDepth(OpticsTex, Water.OpticsRect, Water.OpticsParams, data.world, bedDepth))
    {
        discard;
        return float4(0.0);
    }

    float4 surface;
    if (!trySurfaceOutput(data, bedDepth, frame, surface))
    {
        discard;
        return float4(0.0);
    }
    return surface;
}
