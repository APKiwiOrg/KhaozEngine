import khaoz.atmosphere;
import khaoz.watercolumn;
import khaoz.waterfft;
import khaoz.wateroptics;
import khaoz.waterparameters;
import khaoz.watershore;
import khaoz.watersky;
import khaoz.watersurfacelight;
import khaoz.waterwaves;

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

struct SurfaceVertex
{
    [[vk::location(0)]] float3 position : TEXCOORD0;
};

struct ClipmapVertex
{
    [[vk::location(0)]] float3 position : TEXCOORD0;
    [[vk::location(1)]] float2 coarse : TEXCOORD1;
    [[vk::location(2)]] float cell : TEXCOORD2;
    [[vk::location(3)]] float morph : TEXCOORD3;
};

struct WaterVaryings
{
    [[vk::location(0)]] float3 vWorldPos : TEXCOORD0;
    [[vk::location(1)]] float2 vRefXz : TEXCOORD1;
    [[vk::location(2)]] float2 vFocusRot : TEXCOORD2;
    float4 position : SV_Position;
};

float3 waterVertexTap(float3 p, float bandCell, out float2 refXz, out float2 focusRot)
{
    // Keep sampling anchored in world space when the render origin changes.
    float2 worldXz = p.xz + Water.RenderOrigin.xz;
    float depth = waterBathymetry(Water, BathyTex, BathySamp, worldXz);
    float band = oceanSurfBand(Water, depth);
    if (Water.FftParams.x > 0.5)
        return p + waterFftDisplacement(Water, OceanMap, OceanSamp,
            worldXz, bandCell, depth, band, refXz, focusRot);

    refXz = worldXz;
    focusRot = float2(1.0, 0.0);
    float3 offset, normal;
    float fold;
    gerstnerEvaluate(worldXz, Water.WaveParams.w, Water.SwellParams, Water.SwellShape, offset, normal, fold);
    return p + offset;
}

[shader("vertex")]
WaterVaryings surfaceVertex(SurfaceVertex input)
{
    WaterVaryings o;
    o.vWorldPos = waterVertexTap(input.position, 0.0, o.vRefXz, o.vFocusRot);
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
        float3 p = waterVertexTap(float3(xz.x, input.position.y, xz.y), input.cell, refXz, focusRot);
        o.vWorldPos += p * weight;
        o.vRefXz += refXz * weight;
        o.vFocusRot += focusRot * weight;
    }
    // Matrix-by-vector evaluation on Metal keeps the rasterized edges aligned with the legacy triangle route.
    o.position = mul(float4(o.vWorldPos, 1.0), transpose(Water.ViewProj));
    return o;
}

[shader("fragment")]
float4 surfaceFragment(WaterVaryings input) : SV_Target0
{
    float3 vWorldPos = input.vWorldPos;
    float2 vRefXz = input.vRefXz, vFocusRot = input.vFocusRot;
    float2 pixel = input.position.xy;

    // Evaluate derivatives before the per-fragment optics and depth branches.
    float footprint = max(fwidth(vWorldPos.x), fwidth(vWorldPos.z));

    // The still-plane footprint stays continuous across displaced triangle edges.
    float eyeHeight = Water.CameraPos.y - Water.SurfShape.z;
    float toStill = eyeHeight > 1e-4 ? eyeHeight / max(Water.CameraPos.y - vWorldPos.y, eyeHeight * 1e-3) : 1.0;
    float2 onStill = Water.CameraPos.xz + (vWorldPos.xz - Water.CameraPos.xz) * toStill;
    float stillFootprint = max(fwidth(onStill.x), fwidth(onStill.y));

    float2 wpAbsXz = vWorldPos.xz + Water.RenderOrigin.xz;

    float bathyDepth = waterBathymetry(Water, BathyTex, BathySamp, wpAbsXz);
    float surfBand = oceanSurfBand(Water, bathyDepth);

    float3 toEye = Water.CameraPos.xyz - vWorldPos;
    float camDist = length(toEye);
    float3 V = camDist > 1e-8 ? toEye / camDist : float3(0.0, 1.0, 0.0);

    float footprintSamples = Water.FootprintParams.x;

    float2 oceanSlope = float2(0.0);
    float oceanFoam = 0.0;
    float oceanLost = 0.0;
    if (Water.FftParams.x > 0.5)
    {
        waterFftShading(Water, OceanMap, OceanSamp, vRefXz, vFocusRot, footprint, footprintSamples,
            bathyDepth, surfBand, oceanSlope, oceanFoam, oceanLost);
    }

    // The pixel centre and inverse raw projection are in the same frame on each backend.
    uint width, height;
    DepthTex.GetDimensions(width, height);
    float groundDepth = DepthTex.Load(int3(int2(pixel), 0)).r;
    float2 ndc = waterNdc(pixel, float2(width, height));
    float4 wp = mul(Water.InvViewProj, float4(ndc, groundDepth, 1.0));
    float3 groundWorld;
    if (Water.ColumnExtinction.w > 0.5) groundWorld = waterColumnGround(Water.InvViewProj, ndc, groundDepth, vWorldPos);
    else groundWorld = wp.xyz / wp.w;
    float depthBelowSurface = vWorldPos.y - groundWorld.y;
    float bedDepth = opticalBedDepth(Water, OpticsTex, vWorldPos, depthBelowSurface);
    float columnDepth = bedDepth;
    if (Water.ColumnExtinction.w > 0.5)
    {
        V = -waterColumnIncident(Water.InvViewProj, ndc);
        columnDepth = waterColumnDepth(Water, groundDepth, bedDepth);
    }

    float3 N;
    float lostSlopeVariance;
    float crestFold = 0.0;
    if (Water.FftParams.x > 0.5)
    {
        N = slopeToNormal(oceanSlope.x, oceanSlope.y, 1.0);
        lostSlopeVariance = oceanLost;
    }
    else
    {
        N = waterProceduralNormal(Water, vRefXz, wpAbsXz, camDist, footprint, stillFootprint, lostSlopeVariance, crestFold);
    }

    float3 Lsun = -normalize(Water.LightDir.xyz);
    float3 reflectColor = waterSkyReflection(Water, Atmosphere, AtmoSkyView, AtmoSkySampler, V, N);
    float ndotv = clamp(dot(N, V), 0.0, 1.0);

    float fx = clamp(1.0 - ndotv, 0.0, 1.0);
    float fresnel = fx * fx * fx * fx * fx;
    float glint = waterSurfaceGlint(Water, N, V, Lsun, ndotv, camDist, footprint, lostSlopeVariance);
    float foam = waterSurfaceFoam(Water, BathyTex, BathySamp, wpAbsXz, vWorldPos.y, bathyDepth,
        surfBand, bedDepth, oceanSlope, oceanFoam, crestFold);
    float shoreFade = waterShoreFade(Water, bedDepth);

    if (Water.ColumnExtinction.w > 0.5)
    {
        float3 bed = ColumnSceneColor.Load(int3(int2(pixel), 0)).rgb;
        ColumnSceneColor.GetDimensions(width, height);
        float3 incident = waterColumnIncident(Water.InvViewProj, waterNdc(pixel, float2(width, height)));
        return float4(waterColumnComposite(Water, WaterLitFrame, Atmosphere, AtmoSkyView, AtmoSkySampler,
            ColumnShadowAtlas, ColumnShadowSampler, bed, pixel, incident, vWorldPos, N, columnDepth,
            reflectColor, fresnel, glint, foam, shoreFade), 1.0);
    }

    float4 surface = waterSurfaceComposite(Water, bedDepth, reflectColor, fresnel, glint, foam, shoreFade);
    if (surface.a <= 0.001) discard;
    float3 transmission;
    surface.rgb = shadeAtmosphereFog(Atmosphere, AtmoSkyView, AtmoSkySampler, surface.rgb,
        vWorldPos, false, Water.SkyParams.y > 0.5, transmission);
    return surface;
}
