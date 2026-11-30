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
