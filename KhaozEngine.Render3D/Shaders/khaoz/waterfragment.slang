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

float finiteWaterFootprint(float width)
{
    return asuint(width) < 0x7f800000u ? width : 1e4;
}

float2 waterRayFootprints(WaterParameters water, float2 ndc, float2 size, float waveHeight)
{
    float3 eye = water.CameraPos.xyz;
    float4x4 inv = water.InvViewProj;
    float2 step = float2(2.0, -2.0) / size;
    float4 pixelX = mul(inv, float4(step.x, 0.0, 0.0, 0.0));
    float4 pixelY = mul(inv, float4(0.0, step.y, 0.0, 0.0));
    float4 depthAxis = mul(inv, float4(0.0, 0.0, 1.0, 0.0));
    float4 point = mul(inv, float4(ndc, 0.0, 1.0));

    bool orthographic = abs(depthAxis.w) < 1e-8;
    float3 ray = orthographic ? depthAxis.xyz : point.xyz - eye * point.w;
    float3 dx = orthographic ? pixelX.xyz : pixelX.xyz - eye * pixelX.w;
    float3 dy = orthographic ? pixelY.xyz : pixelY.xyz - eye * pixelY.w;

    // A ray that grazes the plane has no bounded intersection.
    float minY = max(max(abs(ray.x), abs(ray.z)) * 1e-4, 1e-8);
    float absY = max(abs(ray.y), minY);
    float safeY = ray.y < 0.0 ? -absY : absY;
    float2 changeX = dx.xz * safeY - ray.xz * dx.y;
    float2 changeY = dy.xz * safeY - ray.xz * dy.y;
    float2 width = abs(changeX) + abs(changeY);
    float largest = max(width.x, width.y);

    if (orthographic)
    {
        // Orthographic pixel steps shift the origins of parallel rays.
        float footprint = finiteWaterFootprint(largest / (absY * max(abs(point.w), 1e-8)));
        return float2(footprint);
    }

    float unitFootprint = largest / (absY * absY);
    float eyeToWave = abs(eye.y - waveHeight);
    float eyeToStill = eye.y - water.SurfShape.z;
    float displaced = finiteWaterFootprint(eyeToWave * unitFootprint);
    float still = eyeToStill > 1e-4 ? finiteWaterFootprint(eyeToStill * unitFootprint) : displaced;
    return float2(displaced, still);
}

public WaterFragmentInputs prepareWaterFragment(WaterParameters water, Texture2D<float4> bathy,
    SamplerState bathySampler, Texture2DArray<float4> ocean, SamplerState oceanSampler,
    Texture2D<float4> depth, WaterVaryings input)
{
    float3 vWorldPos = input.vWorldPos;
    float2 vRefXz = input.vRefXz, vFocusRot = input.vFocusRot;
    float2 pixel = input.position.xy;

    uint width, height;
    depth.GetDimensions(width, height);
    float2 size = float2(width, height);
    float2 ndc = waterNdc(pixel, size);
    float2 footprints = waterRayFootprints(water, ndc, size, vWorldPos.y);
    float footprint = footprints.x;
    float stillFootprint = footprints.y;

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
    float groundDepth = depth.Load(int3(int2(pixel), 0)).r;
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
