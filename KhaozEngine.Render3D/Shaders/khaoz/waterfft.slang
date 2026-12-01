module "khaoz.waterfft";

import khaoz.waterparameters;
import khaoz.watershore;
import khaoz.waterwaves;

public static const int KE_MAX_CASCADES = 3;
public static const float KE_OCEAN_TWO_PI = 6.28318531;
public static const float KE_FOCUS_MIN_D2 = 1e-8;
public static const float KE_FOCUS_UNIT_TOL = 1e-6;
public static const float KE_WARP_PEAK = 1.7;
public static const float KE_WARP_FREQ_B = 0.57;

public float oceanTile(WaterParameters water, int i) { return i == 0 ? water.FftTiles.x : (i == 1 ? water.FftTiles.y : water.FftTiles.z); }
public float oceanVariance(WaterParameters water, int i) { return i == 0 ? water.FftVariance.x : (i == 1 ? water.FftVariance.y : water.FftVariance.z); }
public float oceanRotCos(WaterParameters water, int i) { return i == 0 ? water.FftRotCos.x : (i == 1 ? water.FftRotCos.y : water.FftRotCos.z); }
public float oceanRotSin(WaterParameters water, int i) { return i == 0 ? water.FftRotSin.x : (i == 1 ? water.FftRotSin.y : water.FftRotSin.z); }

// Match the FFT producer texel centres at integer lattice positions.
public float2 oceanUv(float2 xz, float tile, float halfTexel) { return xz / tile + halfTexel; }

public float oceanTexel(WaterParameters water, float tile) { return tile / max(water.FftParams.z, 1.0); }

public float oceanMip(WaterParameters water, float spacing, float texel, float samples)

{
    float maxMip = water.FftParams.w;
    if (maxMip <= 0.0 || spacing <= 0.0 || texel <= 1e-9 || samples <= 0.0) return 0.0;
    float want = spacing * max(samples, 1.0) / (2.0 * texel);
    if (want <= 1.0) return 0.0;
    return min(log2(want), maxMip);
}

public float2 oceanRotAdd(float2 a, float2 b) { return float2(a.x * b.x - a.y * b.y, a.y * b.x + a.x * b.y); }

public float2 oceanToSample(float2 xz, float2 cs) { return float2(cs.x * xz.x + cs.y * xz.y, cs.x * xz.y - cs.y * xz.x); }

public float2 oceanToWorld(float2 v, float2 cs) { return float2(cs.x * v.x - cs.y * v.y, cs.y * v.x + cs.x * v.y); }

public float2 oceanUnitRot(float2 cs)

{
    float l2 = dot(cs, cs);
    if (l2 <= KE_FOCUS_MIN_D2) return float2(1.0, 0.0);
    if (abs(l2 - 1.0) <= KE_FOCUS_UNIT_TOL) return cs;
    return cs * rsqrt(l2);
}

public float2 oceanFocusRot(WaterParameters water, float2 xz)

{
    if (water.FftFocus.z <= 0.0) return float2(1.0, 0.0);
    float2 toFocus = water.FftFocus.xy - xz;
    float d2 = dot(toFocus, toFocus);
    if (d2 <= KE_FOCUS_MIN_D2) return float2(1.0, 0.0);
    float delta = atan2(toFocus.y, toFocus.x) - water.FftFocus.w;
    delta = atan2(sin(delta), cos(delta));
    float phi = water.FftFocus.z * delta;
    return float2(cos(phi), sin(phi));
}

public float4 oceanSectors(WaterParameters water, float2 focusRot)

{
    if (water.FftFocus.z <= 0.0) return float4(1.0, 0.0, 0.0, 1.0);
    float phi = atan2(focusRot.y, focusRot.x);
    float m = phi * water.FftSector.x / KE_OCEAN_TWO_PI;
    float m0 = floor(m);
    float t = m - m0;
    float a0 = m0 * KE_OCEAN_TWO_PI / water.FftSector.x;
    float norm = rsqrt(max((1.0 - t) * (1.0 - t) + t * t, 1e-8));
    return float4(cos(a0), sin(a0), t, norm);
}

public float2 oceanWarp(WaterParameters water, float2 xz)

{
    float amp = water.FftRotCos.w;
    if (amp <= 0.0) return xz;
    float k = KE_OCEAN_TWO_PI / max(water.FftRotSin.w, 1.0);
    float ax = sin(xz.y * k) + 0.7 * sin(xz.x * k * KE_WARP_FREQ_B);
    float az = cos(xz.x * k) + 0.7 * cos(xz.y * k * KE_WARP_FREQ_B);
    return xz + float2(ax, az) * (amp / KE_WARP_PEAK);
}

public float3 waterFftDisplacement(WaterParameters water, Texture2DArray<float4> OceanMap, SamplerState OceanSamp,
    float2 aXz, float bandCell, float tapDepth, float tapBand, out float2 tapRef, out float2 tapRot)
{
    int nc = clamp(int(water.FftParams.y + 0.5), 1, KE_MAX_CASCADES);
    float halfTexel = 0.5 / max(water.FftParams.z, 1.0);
    tapRot = oceanFocusRot(water, aXz);
    tapRef = oceanWarp(water, aXz);
    float4 sec = oceanSectors(water, tapRot);
    float2 csHi = oceanRotAdd(sec.xy, water.FftSector.yz);
    float wLo = (1.0 - sec.z) * sec.w, wHi = sec.z * sec.w;
    float3 oceanDisp = float3(0.0);
    for (int i = 0; i < KE_MAX_CASCADES; i++)
    {
        if (i >= nc) break;
        float2 off = float2(oceanRotCos(water, i), oceanRotSin(water, i));
        float2 cs = oceanRotAdd(sec.xy, off);

        float shoal = oceanShoal(water, tapDepth, tapBand, i);

        float lod = oceanMip(water, bandCell, oceanTexel(water, oceanTile(water, i)), water.FootprintParams.z);
        float2 uv = oceanUv(oceanToSample(tapRef, cs), oceanTile(water, i), halfTexel);
        float4 dm = OceanMap.SampleLevel(OceanSamp, float3(uv, float(i)), lod);
        float2 dxz = oceanToWorld(dm.xz, cs);
        oceanDisp += float3(dxz.x, dm.y, dxz.y) * (wLo * shoal);

        if (wHi > 0.0)

        {
            float2 cs2 = oceanRotAdd(csHi, off);
            float2 uv2 = oceanUv(oceanToSample(tapRef, cs2), oceanTile(water, i), halfTexel);
            float4 dm2 = OceanMap.SampleLevel(OceanSamp, float3(uv2, float(i)), lod);
            float2 dxz2 = oceanToWorld(dm2.xz, cs2);
            oceanDisp += float3(dxz2.x, dm2.y, dxz2.y) * (wHi * shoal);
        }
    }
    return oceanDisp;
}

public void waterFftShading(WaterParameters water, Texture2DArray<float4> OceanMap, SamplerState OceanSamp,
    float2 vRefXz, float2 vFocusRot, float footprint, float footprintSamples, float bathyDepth, float surfBand,
    out float2 oceanSlope, out float oceanFoam, out float oceanLost)
{
    oceanSlope = float2(0.0);
    oceanFoam = 0.0;
    oceanLost = 0.0;
    int nc = clamp(int(water.FftParams.y + 0.5), 1, KE_MAX_CASCADES);
    float res = max(water.FftParams.z, 1.0);
    float halfTexel = 0.5 / res;
    float2 focusRot = water.FftFocus.z > 0.0 ? oceanUnitRot(vFocusRot) : float2(1.0, 0.0);
    float4 sec = oceanSectors(water, focusRot);
    float2 csHi = oceanRotAdd(sec.xy, water.FftSector.yz);

    float wLo = (1.0 - sec.z) * sec.w, wHi = sec.z * sec.w;
    for (int i = 0; i < KE_MAX_CASCADES; i++)
    {
        if (i >= nc) break;
        float tile = oceanTile(water, i);
        float texel = tile / res;
        float2 off = float2(oceanRotCos(water, i), oceanRotSin(water, i));
        float2 cs = oceanRotAdd(sec.xy, off);

        float keepAll = rippleResolve(2.0 * texel, footprint, footprintSamples);

        float lod = oceanMip(water, footprint, texel, footprintSamples);
        float keep = lod > 0.0 ? rippleResolve(2.0 * texel * exp2(lod), footprint, footprintSamples) : keepAll;

        float shoal = oceanShoal(water, bathyDepth, surfBand, i);

        // Derivative layers follow the displacement layers.
        float4 d = OceanMap.SampleLevel(OceanSamp, float3(oceanUv(oceanToSample(vRefXz, cs), tile, halfTexel), float(nc + i)), lod);
        oceanSlope += oceanToWorld(d.xy, cs) * (keep * wLo * shoal);
        float foam = d.z * (1.0 - sec.z);
        if (wHi > 0.0)
        {
            float2 cs2 = oceanRotAdd(csHi, off);
            float4 d2 = OceanMap.SampleLevel(OceanSamp, float3(oceanUv(oceanToSample(vRefXz, cs2), tile, halfTexel), float(nc + i)), lod);
            oceanSlope += oceanToWorld(d2.xy, cs2) * (keep * wHi * shoal);
            foam += d2.z * sec.z;
        }

        oceanFoam = max(oceanFoam, foam * shoal);
        oceanLost += oceanVariance(water, i) * shoal * shoal * (1.0 - keepAll * keepAll);
    }
}
