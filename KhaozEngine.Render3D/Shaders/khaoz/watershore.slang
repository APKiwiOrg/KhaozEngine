module "khaoz.watershore";

import khaoz.waterparameters;

public static const float KE_SHOAL_TANH_LIMIT = 20.0;
public static const float KE_SURF_BACK_GAIN = 6.0;
public static const float KE_BATHY_DEEP = 1e4;
public static const float KE_SURF_MAX_BIAS = 0.95;
public static const float KE_SURF_WASH_START = 0.6;
public static const float KE_SURF_AMP_FLOOR = 0.1;
public static const float KE_SURF_BAND_GATE = 0.25;

float oceanWavenumber(WaterParameters water, int i) { return i == 0 ? water.FftWave.x : (i == 1 ? water.FftWave.y : water.FftWave.z); }

public float2 oceanBathyUv(WaterParameters water, float2 xz) { return (xz - water.BathyRect.xy) * water.BathyRect.zw; }

bool oceanBathyInside(float2 uv) { return uv.x >= 0.0 && uv.y >= 0.0 && uv.x <= 1.0 && uv.y <= 1.0; }

public float oceanSurfBand(WaterParameters water, float depth)
{
    float db = water.SurfParams.y;
    if (water.BathyParams.x <= 0.5 || db <= 0.0) return 0.0;
    if (depth <= 0.0) return 1.0;
    float t = clamp((db - depth) / (max(water.SurfParams.z, 1e-3) * db), 0.0, 1.0);
    return smoothstep(0.0, 1.0, t);
}

public float oceanShoal(WaterParameters water, float depth, float band, int cascade)
{
    float strength = water.BathyParams.y;
    if (water.BathyParams.x <= 0.5 || strength <= 0.0) return 1.0;
    float d = max(depth, 0.0) * max(water.BathyParams.z, 1e-4);
    float k = oceanWavenumber(water, cascade);
    float taper = k <= 0.0 ? 1.0 : tanh(min(k * d, KE_SHOAL_TANH_LIMIT));

    taper *= 1.0 - clamp(water.SurfShape.y, 0.0, 1.0) * clamp(band, 0.0, 1.0);
    return lerp(1.0, taper, clamp(strength, 0.0, 1.0));
}

public float oceanSurge(WaterParameters water, float riseN, float backFace)
{
    float b = clamp(water.SurfParams.w, 0.0, KE_SURF_MAX_BIAS);
    float crest = smoothstep(b, 1.0, riseN);
    float trail = smoothstep(b - max(water.SurfShape.x, 1e-3), b, riseN) * clamp(backFace, 0.0, 1.0);
    return clamp(max(crest, trail), 0.0, 1.0);
}

public float oceanRiseN(WaterParameters water, float rise, float atten)
{
    float amp = 0.5 * max(water.BathyParams.w, 1e-3);
    return rise / max(amp * atten, KE_SURF_AMP_FLOOR * amp);
}

public float oceanSurfFoam(float band, float surge)
{
    float b = clamp(band, 0.0, 1.0);

    float gate = smoothstep(0.0, KE_SURF_BAND_GATE, b);
    return clamp(gate * max(surge, smoothstep(KE_SURF_WASH_START, 1.0, b)), 0.0, 1.0);
}

public float waterBathymetryDepth(Texture2D<float4> bathy, SamplerState bathySampler, float2 uv)
{
    return oceanBathyInside(uv) ? bathy.SampleLevel(bathySampler, uv, 0.0).r : KE_BATHY_DEEP;
}

public float waterBathymetry(WaterParameters water, Texture2D<float4> bathy, SamplerState bathySampler, float2 worldXz)
{
    if (water.BathyParams.x <= 0.5) return KE_BATHY_DEEP;
    return waterBathymetryDepth(bathy, bathySampler, oceanBathyUv(water, worldXz));
}

static const float KE_WHITECAP_SOFTNESS = 0.18;
static const float KE_FFT_BREAKUP_SPAN = 0.5;

float foamPattern(float2 xz, float scrollTime, float scale)
{
    float s = max(scale, 1e-4);
    float2 p = xz / s;
    float2 d1 = float2(0.86602540, 0.5);
    float2 d2 = float2(-0.34202014, 0.93969262);
    float2 d3 = float2(0.76604444, -0.64278761);
    float a = 1.00 * sin(dot(d1, p) * 1.0 + scrollTime * 0.90);
    float b = 0.75 * sin(dot(d2, p) * 1.41421356 + scrollTime * -1.27);
    float c = 0.55 * sin(dot(d3, p) * 2.23606798 + scrollTime * 0.61);
    return smoothstep(-0.30, 0.42, (a + b + c) * 0.43478261);
}

float fftFoamBreakup(float oceanFoam)
{
    return smoothstep(0.0, KE_FFT_BREAKUP_SPAN, clamp(oceanFoam, 0.0, 1.0));
}

float surfFoamAt(WaterParameters water, Texture2D<float4> bathy, SamplerState bathySampler,
    float2 worldXz, float worldY, float bathyDepth, float surfBand, float2 oceanSlope)
{
    if (water.SurfParams.x <= 0.0 || surfBand <= 0.0) return 0.0;
    float e = max(water.SurfShape.w, 1e-3);
    float2 uvx = oceanBathyUv(water, worldXz + float2(e, 0.0));
    float2 uvz = oceanBathyUv(water, worldXz + float2(0.0, e));
    float dX = waterBathymetryDepth(bathy, bathySampler, uvx) - bathyDepth;
    float dZ = waterBathymetryDepth(bathy, bathySampler, uvz) - bathyDepth;
    float2 upBeach = float2(-dX, -dZ);
    float ul = length(upBeach);
    float2 onshore = ul > 1e-6 ? upBeach / ul : float2(0.0);
    float riseN = oceanRiseN(water, worldY - water.SurfShape.z, oceanShoal(water, bathyDepth, surfBand, 0));
    float back = clamp(dot(oceanSlope, onshore) * KE_SURF_BACK_GAIN, 0.0, 1.0);
    return clamp(oceanSurfFoam(surfBand, oceanSurge(water, riseN, back)) * water.SurfParams.x, 0.0, 1.0);
}

public float waterSurfaceFoam(WaterParameters water, Texture2D<float4> bathy, SamplerState bathySampler,
    float2 worldXz, float worldY, float bathyDepth, float surfBand, float bedDepth,
    float2 oceanSlope, float oceanFoam, float crestFold)
{
    float foamStrength = water.FoamParams.x;
    float foam = 0.0;
    if (foamStrength > 0.0 || (water.BathyParams.x > 0.5 && water.SurfParams.x > 0.0))
    {
        float threshold = 1.0 - clamp(water.FoamParams.y, 0.0, 1.0);

        float crest = water.FftParams.x > 0.5
            ? oceanFoam
            : smoothstep(threshold, threshold + KE_WHITECAP_SOFTNESS, crestFold);
        float shoreWidth = water.FoamParams.z;
        float band = shoreWidth <= 0.0 ? 0.0
            : 1.0 - smoothstep(0.0, 1.0, clamp(bedDepth / shoreWidth, 0.0, 1.0));

        float mask = water.FftParams.x > 0.5
            ? fftFoamBreakup(oceanFoam)
            : foamPattern(worldXz, water.WaveParams.w * water.WaveParams.y, water.FoamParams.w);
        float surf = surfFoamAt(water, bathy, bathySampler, worldXz, worldY, bathyDepth, surfBand, oceanSlope);

        foam = clamp(max(max(crest, band) * mask * foamStrength, surf), 0.0, 1.0);
    }
    return foam;
}

public float waterShoreFade(WaterParameters water, float bedDepth)
{
    float shoreFadeDist = water.ShoreGlint.x;
    return shoreFadeDist <= 0.0 ? 1.0 : smoothstep(0.0, 1.0, clamp(bedDepth / shoreFadeDist, 0.0, 1.0));
}
