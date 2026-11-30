module "khaoz.waterwaves";

import khaoz.waterparameters;

public static const float KE_GRAVITY = 9.81;
public static const float KE_LAMBDA_DECAY = 0.685;
public static const float KE_TWO_PI = 6.28318531;
public static const float KE_SEED_STRIDE = 1.61803399;
public static const int   KE_MAX_SWELL = 8;

public float gerstnerLambdaSum(float wavelength, int n)
{
    return wavelength * (1.0 - pow(KE_LAMBDA_DECAY, float(n))) / (1.0 - KE_LAMBDA_DECAY);
}

void gerstnerComponent(int i, int n, float lambdaSum, float4 swellParams, float4 swellShape, out float2 d, out float k, out float a, out float omega,
                       out float q, out float ph)
{
    float fi = n > 1 ? float(i) / float(n - 1) : 0.5;
    float fan = fi * 2.0 - 1.0;
    fan *= 0.55 + 0.45 * abs(fan);
    float angle = swellParams.z + swellParams.w * fan;
    float lambda = swellParams.y * pow(KE_LAMBDA_DECAY, float(i));
    k = KE_TWO_PI / lambda;
    a = swellParams.x * lambda / lambdaSum;
    omega = sqrt(KE_GRAVITY * k) * swellShape.y;
    q = a > 1e-6 ? swellShape.x / (k * a * float(n)) : 0.0;
    ph = swellShape.w * float(i + 1) * KE_SEED_STRIDE;
    d = float2(cos(angle), sin(angle));
}

public void gerstnerEvaluate(float2 aXz, float time, float4 swellParams, float4 swellShape, out float3 offset, out float3 normal, out float fold)
{
    offset = float3(0.0);
    normal = float3(0.0, 1.0, 0.0);
    fold = 0.0;
    if (!(swellParams.x > 0.0 && swellParams.y > 0.0)) return;
    int n = clamp(int(swellShape.z + 0.5), 1, KE_MAX_SWELL);
    float lambdaSum = gerstnerLambdaSum(swellParams.y, n);
    float nx = 0.0, nz = 0.0, nyLoss = 0.0;
    float jxx = 0.0, jzz = 0.0, jxz = 0.0;
    for (int i = 0; i < KE_MAX_SWELL; i++)
    {
        if (i >= n) break;
        float2 d; float k, a, omega, q, ph;
        gerstnerComponent(i, n, lambdaSum, swellParams, swellShape, d, k, a, omega, q, ph);
        float phase = k * (d.x * aXz.x + d.y * aXz.y) - omega * time + ph;
        float s = sin(phase), cs = cos(phase);

        float qa = q * a;
        offset.x += qa * d.x * cs;
        offset.z += qa * d.y * cs;
        offset.y += a * s;

        float wa = k * a;
        nx += d.x * wa * cs;
        nz += d.y * wa * cs;
        nyLoss += q * wa * s;

        float qka = q * k * a;
        jxx += qka * d.x * d.x * s;
        jzz += qka * d.y * d.y * s;
        jxz += qka * d.x * d.y * s;
    }
    float3 nv = float3(-nx, 1.0 - nyLoss, -nz);
    float nl = length(nv);
    normal = nl > 1e-8 ? nv / nl : float3(0.0, 1.0, 0.0);
    float jXX = 1.0 - jxx, jZZ = 1.0 - jzz, jXZ = -jxz;
    float determinant = jXX * jZZ - jXZ * jXZ;
    fold = max(0.0, 1.0 - determinant) / max(swellShape.x, 1e-4);
}

public static const int   KE_MAX_RIPPLES = 12;
public static const float KE_GOLDEN_ANGLE = 2.39996323;
public static const float KE_PHASE_STRIDE = 4.74311;
public static const float KE_LEGACY_SLOPE_VARIANCE = 2.72317;

float2 domainWarp(float2 xz, float scrollTime, float waveScale, float warpStrength)
{
    if (warpStrength <= 0.0) return xz;
    float scale = max(waveScale, 1e-4);
    float k = 0.21 / scale;
    float wt = scrollTime * 0.23;
    float ax = sin(xz.y * k + wt) + 0.7 * sin(xz.x * k * 0.57 - wt * 1.31);
    float az = cos(xz.x * k - wt * 0.79) + 0.7 * cos(xz.y * k * 0.57 + wt * 1.17);
    return xz + float2(ax, az) * (warpStrength * scale);
}

public float detailScaleFor(float camDist, float fadeDistance, float distantScale)
{
    if (fadeDistance <= 0.0) return 1.0;
    float s = smoothstep(0.0, fadeDistance, camDist);
    return lerp(1.0, clamp(distantScale, 0.0, 1.0), s);
}

public float rippleResolve(float wavelength, float footprint, float samples)
{
    if (footprint <= 0.0 || samples <= 0.0) return 1.0;
    float need = footprint * samples;
    if (need <= 1e-8) return 1.0;
    return smoothstep(0.0, 1.0, clamp(wavelength / need, 0.0, 1.0));
}

public float3 waterSlope(float2 xz, float time, float waveScale, float waveSpeed, float warpStrength, float detail,
                float footprint, float samples, float4 rippleSpectrum)
                {
    float scale = max(waveScale, 1e-4);
    float k0 = 1.0 / scale;
    float t = time * waveSpeed;
    float2 p = domainWarp(xz, t, waveScale, warpStrength);

    int n = clamp(int(rippleSpectrum.x + 0.5), 1, KE_MAX_RIPPLES);
    float lac = max(rippleSpectrum.y, 1.01);
    float g = clamp(rippleSpectrum.z, 0.05, 1.5);
    float seed = rippleSpectrum.w;

    float r = g * lac;
    float rr = r * r;
    float sumSq = abs(1.0 - rr) < 1e-6 ? float(n) : (1.0 - pow(rr, float(n))) / (1.0 - rr);
    float norm = sqrt(KE_LEGACY_SLOPE_VARIANCE / max(sumSq, 1e-6));

    float dhdx = 0.0, dhdz = 0.0, lost = 0.0;
    for (int i = 0; i < KE_MAX_RIPPLES; i++)
    {
        if (i >= n) break;
        float fi = float(i);
        float angle = seed + fi * KE_GOLDEN_ANGLE;
        float k = k0 * pow(lac, fi);
        float slopeAmp = norm * k0 * pow(r, fi);
        float scroll = sqrt(pow(lac, fi));
        float phase = fi * KE_PHASE_STRIDE + seed * (fi + 1.0) * 1.61803399;
        float2 d = float2(cos(angle), sin(angle));

        float keep = rippleResolve(KE_TWO_PI / max(k, 1e-8), footprint, samples);
        if (i > 0) keep *= detail;

        float gg = slopeAmp * keep * cos(dot(d, p) * k + t * scroll + phase);
        dhdx += gg * d.x;
        dhdz += gg * d.y;
        lost += slopeAmp * slopeAmp * (1.0 - keep * keep) * 0.5;
    }
    return float3(dhdx, dhdz, lost);
}

public float3 slopeToNormal(float dhdx, float dhdz, float normalStrength)
{
    float3 n = float3(-dhdx * normalStrength, 1.0, -dhdz * normalStrength);
    float len = length(n);
    return len > 1e-8 ? n / len : float3(0.0, 1.0, 0.0);
}

static const float KE_FOLD_FLOOR = 0.73;
static const float KE_FOLD_SAMPLES = 80.0;

public float3 waterProceduralNormal(WaterParameters water, float2 refXz, float2 worldXz,
    float camDist, float footprint, float stillFootprint, out float lostSlopeVariance, out float crestFold)
{
    float time = water.WaveParams.w;
    float waveScale = water.WaveParams.x;
    float waveSpeed = water.WaveParams.y;
    float normalStrength = water.WaveParams.z;
    float warpStrength = water.DetailParams.x;
    float detail = detailScaleFor(camDist, water.DetailParams.y, water.DetailParams.z);
    float footprintSamples = water.FootprintParams.x;
    float3 nSwell, swellOffset;
    float swellFold;
    gerstnerEvaluate(refXz, time, water.SwellParams, water.SwellShape, swellOffset, nSwell, swellFold);

    float3 slope = waterSlope(worldXz, time, waveScale, waveSpeed, warpStrength, detail,
                            footprint, footprintSamples, water.RippleSpectrum);
    float3 ripple = slopeToNormal(slope.x, slope.y, normalStrength);

    float swellAtten = 1.0;
    float swellLostVar = 0.0;
    float foldAtten = 1.0;
    float swAmp = water.SwellParams.x, swLambda = water.SwellParams.y;
    if (swAmp > 0.0 && swLambda > 0.0)
    {
        int sn = clamp(int(water.SwellShape.z + 0.5), 1, KE_MAX_SWELL);
        float lambdaSum = gerstnerLambdaSum(swLambda, sn);
        float swSlopeAmp = KE_TWO_PI * swAmp / max(lambdaSum, 1e-6);
        float keepSum = 0.0, foldKeepSum = 0.0;
        for (int i = 0; i < KE_MAX_SWELL; i++)
        {
            if (i >= sn) break;
            float componentLambda = swLambda * pow(KE_LAMBDA_DECAY, float(i));
            keepSum += rippleResolve(componentLambda, footprint, footprintSamples);
            foldKeepSum += rippleResolve(componentLambda, stillFootprint, KE_FOLD_SAMPLES);
        }
        swellAtten = keepSum / float(sn);
        swellLostVar = float(sn) * swSlopeAmp * swSlopeAmp * 0.5 * (1.0 - swellAtten * swellAtten);
        foldAtten = KE_FOLD_FLOOR + (1.0 - KE_FOLD_FLOOR) * (foldKeepSum / float(sn));
    }
    crestFold = swellFold * foldAtten;

    float3 nSum = float3(nSwell.x * swellAtten + ripple.x, nSwell.y, nSwell.z * swellAtten + ripple.z);
    float nLen = length(nSum);
    lostSlopeVariance = slope.z * normalStrength * normalStrength + swellLostVar;
    return nLen > 1e-8 ? nSum / nLen : float3(0.0, 1.0, 0.0);
}
