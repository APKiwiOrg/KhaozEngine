module "khaoz.waterfragment";

import khaoz.atmosphere;
import khaoz.watercolumn;
import khaoz.waterfft;
import khaoz.watergeometry;
import khaoz.wateroptics;
import khaoz.waterparameters;
import khaoz.watershore;
import khaoz.watersky;
import khaoz.watersurfacelight;
import khaoz.waterwaves;

public struct WaterFragmentInputs
{
    public float3 world;
    public float2 reference;
    public float2 pixel;
    public float2 ndc;
    public float footprint;
    public float stillFootprint;
    public float2 absoluteXZ;
    public float bathyDepth;
    public float surfBand;
    public float3 view;
    public float cameraDistance;
    public float2 oceanSlope;
    public float oceanFoam;
    public float oceanLost;
    public float groundDepth;
    public float legacyDepth;
};

public struct WaterSurfaceLighting
{
    public float3 normal;
    public float columnDepth;
    public float3 reflection;
    public float fresnel;
    public float glint;
    public float foam;
    public float shoreFade;
};

public struct WaterSurfaceFrame
{
    public float3 view;
    public float3 normal;
    public float lostSlopeVariance;
    public float crestFold;
    public float3 reflection;
};

public WaterFragmentInputs prepareWaterFragment(WaterParameters water, Texture2D<float4> bathy,
    SamplerState bathySampler, Texture2DArray<float4> ocean, SamplerState oceanSampler,
    Texture2D<float4> depth, WaterVaryings input)
{
    float3 vWorldPos = input.vWorldPos;
    float2 vRefXz = input.vRefXz, vFocusRot = input.vFocusRot;
    float2 pixel = input.position.xy;

    // Evaluate derivatives before the per-fragment optics and depth branches.
    float footprint = max(fwidth(vWorldPos.x), fwidth(vWorldPos.z));

    // The still-plane footprint stays continuous across displaced triangle edges.
    float eyeHeight = water.CameraPos.y - water.SurfShape.z;
    float toStill = eyeHeight > 1e-4 ? eyeHeight / max(water.CameraPos.y - vWorldPos.y, eyeHeight * 1e-3) : 1.0;
    float2 onStill = water.CameraPos.xz + (vWorldPos.xz - water.CameraPos.xz) * toStill;
    float stillFootprint = max(fwidth(onStill.x), fwidth(onStill.y));

    float2 wpAbsXz = vWorldPos.xz + water.RenderOrigin.xz;

    float bathyDepth = waterBathymetry(water, bathy, bathySampler, wpAbsXz);
    float surfBand = oceanSurfBand(water, bathyDepth);

    float3 toEye = water.CameraPos.xyz - vWorldPos;
    float camDist = length(toEye);
    float3 V = camDist > 1e-8 ? toEye / camDist : float3(0.0, 1.0, 0.0);

    float footprintSamples = water.FootprintParams.x;

    float2 oceanSlope = float2(0.0);
    float oceanFoam = 0.0;
    float oceanLost = 0.0;
    if (water.FftParams.x > 0.5)
    {
        waterFftShading(water, ocean, oceanSampler, vRefXz, vFocusRot, footprint, footprintSamples,
            bathyDepth, surfBand, oceanSlope, oceanFoam, oceanLost);
    }

    // The pixel centre and inverse raw projection are in the same frame on each backend.
    uint width, height;
    depth.GetDimensions(width, height);
    float groundDepth = depth.Load(int3(int2(pixel), 0)).r;
    float2 ndc = waterNdc(pixel, float2(width, height));
    float4 wp = mul(water.InvViewProj, float4(ndc, groundDepth, 1.0));
    float3 groundWorld;
    if (water.ColumnExtinction.w > 0.5) groundWorld = waterColumnGround(water.InvViewProj, ndc, groundDepth, vWorldPos);
    else groundWorld = wp.xyz / wp.w;
    float depthBelowSurface = vWorldPos.y - groundWorld.y;
    return WaterFragmentInputs(vWorldPos, vRefXz, pixel, ndc, footprint, stillFootprint, wpAbsXz,
        bathyDepth, surfBand, V, camDist, oceanSlope, oceanFoam, oceanLost, groundDepth, depthBelowSurface);
}

public WaterSurfaceFrame prepareWaterSurfaceFrame(WaterParameters water, AtmosphereParameters atmosphere,
    Texture2D<float4> sky, SamplerState skySampler, WaterFragmentInputs data)
{
    float3 V = data.view;
    if (water.ColumnExtinction.w > 0.5)
        V = -waterColumnIncident(water.InvViewProj, data.ndc);

    float3 N;
    float lostSlopeVariance;
    float crestFold = 0.0;
    if (water.FftParams.x > 0.5)
    {
        N = slopeToNormal(data.oceanSlope.x, data.oceanSlope.y, 1.0);
        lostSlopeVariance = data.oceanLost;
    }
    else
    {
        N = waterProceduralNormal(water, data.reference, data.absoluteXZ, data.cameraDistance, data.footprint,
            data.stillFootprint, lostSlopeVariance, crestFold);
    }

    float3 reflectColor = waterSkyReflection(water, atmosphere, sky, skySampler, V, N);
    return WaterSurfaceFrame(V, N, lostSlopeVariance, crestFold, reflectColor);
}

public WaterSurfaceLighting waterSurfaceLighting(WaterParameters water, Texture2D<float4> bathy,
    SamplerState bathySampler, WaterFragmentInputs data, float bedDepth, WaterSurfaceFrame frame)
{
    float columnDepth = bedDepth;
    if (water.ColumnExtinction.w > 0.5)
        columnDepth = waterColumnDepth(water, data.groundDepth, bedDepth);

    float3 N = frame.normal, V = frame.view;
    float3 Lsun = -normalize(water.LightDir.xyz);
    float ndotv = clamp(dot(N, V), 0.0, 1.0);

    float fx = clamp(1.0 - ndotv, 0.0, 1.0);
    float fresnel = fx * fx * fx * fx * fx;
    float glint = waterSurfaceGlint(water, N, V, Lsun, ndotv, data.cameraDistance, data.footprint, frame.lostSlopeVariance);
    float foam = waterSurfaceFoam(water, bathy, bathySampler, data.absoluteXZ, data.world.y, data.bathyDepth,
        data.surfBand, bedDepth, data.oceanSlope, data.oceanFoam, frame.crestFold);
    float shoreFade = waterShoreFade(water, bedDepth);

    return WaterSurfaceLighting(N, columnDepth, frame.reflection, fresnel, glint, foam, shoreFade);
}

public float4 waterColumnOutput(WaterParameters water, WaterColumnFrame frame, AtmosphereParameters atmosphere,
    Texture2D<float4> sky, SamplerState skySampler, Texture2D<float4> atlas, SamplerState shadowSampler,
    Texture2D<float4> copiedColor, WaterFragmentInputs data, WaterSurfaceLighting lighting)
{
    float3 bed = copiedColor.Load(int3(int2(data.pixel), 0)).rgb;
    uint width, height;
    copiedColor.GetDimensions(width, height);
    float3 incident = waterColumnIncident(water.InvViewProj, waterNdc(data.pixel, float2(width, height)));
    return float4(waterColumnComposite(water, frame, atmosphere, sky, skySampler, atlas, shadowSampler,
        bed, data.pixel, incident, data.world, lighting.normal, lighting.columnDepth,
        lighting.reflection, lighting.fresnel, lighting.glint, lighting.foam, lighting.shoreFade), 1.0);
}

public bool tryWaterSurfaceOutput(WaterParameters water, AtmosphereParameters atmosphere, Texture2D<float4> sky,
    SamplerState skySampler, float3 world, float bedDepth, WaterSurfaceLighting lighting, out float4 surface)
{
    surface = waterSurfaceComposite(water, bedDepth, lighting.reflection, lighting.fresnel,
        lighting.glint, lighting.foam, lighting.shoreFade);
    if (surface.a <= 0.001) return false;
    float3 transmission;
    surface.rgb = shadeAtmosphereFog(atmosphere, sky, skySampler, surface.rgb, world, false,
        water.SkyParams.y > 0.5, transmission);
    return true;
}
