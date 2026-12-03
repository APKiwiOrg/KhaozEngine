module "khaoz.temporalDetail";

import khaoz.temporalParameters;

#ifndef KHAOZ_TEMPORAL_FINE_DISTRUST
#define KHAOZ_TEMPORAL_FINE_DISTRUST 1
#endif

public struct TemporalFineHistory
{
    public Texture2D<float4> color;
    public Texture2D<float4> classification;
};

public struct TemporalFinePixel
{
    public float4 mean;
    public float4 a;
    public float4 b;
    public float4 c;
    public float4 d;
    public float4 transport;
    public float4 classification;
};

public bool detailStill(float motion) { return !(motion >= 0.0078125); }

public uint detailDistrust(uint flags) { return flags & uint(KHAOZ_TEMPORAL_FINE_DISTRUST); }

public bool detailCheckCandidateLock(float motion)
{
#ifdef KHAOZ_TEMPORAL_FINE_IGNORE_LOCK
    return false;
#else
    return motion <= ShimmerStillPixels;
#endif
}

public bool detailGate(TemporalFineHistory history, int2 pixel, float2 displaySize, float motion)
{
    [branch] if (detailStill(motion)) return false;
    uint distrust = 0u;
    int2 last = int2(displaySize) - int2(1);
    for (int y = -1; y <= 1; y++)
        for (int x = -1; x <= 1; x++)
            distrust |= uint(round(history.classification.Load(int3(clamp(pixel + int2(x, y), int2(0), last), 0)).r * 255.0));
    return detailDistrust(distrust) == 0u;
}

bool detailFinite(float v) { return (asuint(v) & 0x7f800000u) != 0x7f800000u; }
bool detailFinite4(float4 v) { return detailFinite(v.x) && detailFinite(v.y) && detailFinite(v.z) && detailFinite(v.w); }

float detailHalf(float v)
{
    if (abs(v) < 0.00006103515625)
    {
        float magnitude = abs(v) * 16777216.0;
        float lower = floor(magnitude);
        float fraction = magnitude - lower;
        float nearest = lower + ((fraction > 0.5 || (fraction == 0.5 && (uint(lower) & 1u) != 0u)) ? 1.0 : 0.0);
        return asfloat(asuint(nearest * 0.000000059604644775390625) | (asuint(v) & 0x80000000u));
    }
    uint bits = asuint(v);
    return asfloat((bits + 0xfffu + ((bits >> 13u) & 1u)) & 0xffffe000u);
}

public float4 detailRound(float4 v) { return float4(detailHalf(v.x), detailHalf(v.y), detailHalf(v.z), detailHalf(v.w)); }

float detailStoredHalf(float v)
{
    if (abs(v) < 0.00006103515625)
        return trunc(v * 16777216.0) * 0.000000059604644775390625;
    return asfloat(asuint(v) & 0xffffe000u);
}

public float detailUpperHalf(float v)
{
    float lower = detailStoredHalf(v);
    if (!(v > lower)) return lower;
    return lower < 0.00006103515625 ? lower + 0.000000059604644775390625
        : asfloat(asuint(lower) + 0x2000u);
}

public float4 detailStoredResult(float4 v)
{
#ifdef KHAOZ_TEMPORAL_FINE_NEAREST
    return detailRound(v);
#else
    return float4(detailStoredHalf(v.x), detailStoredHalf(v.y), detailStoredHalf(v.z), detailStoredHalf(v.w));
#endif
}

public float detailRetention(float3 r, float3 current, float3 mean, float weight, bool accepted)
{
    if (!accepted || !detailFinite4(float4(r, 0.0)) || !detailFinite4(float4(current, 0.0))
        || !detailFinite4(float4(mean, 0.0))) return 0.0;
    float3 h = mean - current;
    float denominator = dot(h, h);
    float cap = clamp(1.0 - weight, 0.0, 1.0);
    return denominator == 0.0 ? cap : clamp(dot(r - current, h) / denominator, 0.0, cap);
}

float4 detailChannel(float r, float4 fetched, float mean, float scalar)
{
    if (!(r >= 0.0 && r <= 65504.0) || !detailFinite4(fetched) || !detailFinite(mean) || !(scalar > 0.0))
        return float4(r);
    float k = scalar;
    float4 delta = fetched - float4(mean);
    [unroll] for (int i = 0; i < 4; i++)
    {
        if (delta[i] < 0.0) k = min(k, r / -delta[i]);
        if (delta[i] > 0.0) k = min(k, (65504.0 - r) / delta[i]);
    }
    float remainderDelta = -((delta.x + delta.y) + delta.z);
    if (remainderDelta < 0.0) k = min(k, r / -remainderDelta);
    if (remainderDelta > 0.0) k = min(k, (65504.0 - r) / remainderDelta);
    float4 children = float4(r) + k * delta;
#ifdef KHAOZ_TEMPORAL_METAL_FUSE_REMAINDER
    // Metal's frozen Fine path uses the fused sign to decide whether to step retention down.
    float remainderChild = mad(k, remainderDelta, r);
#else
    float remainderChild = r + k * remainderDelta;
#endif
    if (any(children < float4(0.0)) || any(children > float4(65504.0))
        || remainderChild < 0.0 || remainderChild > 65504.0)
    {
        k = k > 0.0 ? asfloat(asuint(k) - 1u) : 0.0;
        children = float4(r) + k * delta;
    }
    if (k == 0.0) return float4(r);
    children = clamp(children, float4(0.0), float4(65504.0));
    float4 stored = detailRound(children);
#ifdef KHAOZ_TEMPORAL_METAL_FUSE_REMAINDER
    // Metal's frozen Fine path fuses the residual before rounding the fourth child to half.
    stored.w = detailHalf(clamp(mad(4.0, r, -((stored.x + stored.y) + stored.z)), 0.0, 65504.0));
#else
    stored.w = detailHalf(clamp(4.0 * r - ((stored.x + stored.y) + stored.z), 0.0, 65504.0));
#endif
    return stored;
}

public void detailChildren(inout float4 r, TemporalFinePixel fine,
    out float4 child0, out float4 child1, out float4 child2, out float4 child3)
{
    child0 = r;
    child1 = r;
    child2 = r;
    child3 = r;
    float retention = fine.transport.z;
    if (!(retention > 0.0) || !detailFinite4(r) || !detailFinite4(fine.mean) || !detailFinite4(fine.a)
        || !detailFinite4(fine.b) || !detailFinite4(fine.c) || !detailFinite4(fine.d)
        || any(r < float4(0.0)) || any(r > float4(65504.0))) return;
    float4 storedR = detailStoredResult(r);
    float4 red = detailChannel(storedR.r, float4(fine.a.r, fine.b.r, fine.c.r, fine.d.r), fine.mean.r, retention);
    float4 green = detailChannel(storedR.g, float4(fine.a.g, fine.b.g, fine.c.g, fine.d.g), fine.mean.g, retention);
    float4 blue = detailChannel(storedR.b, float4(fine.a.b, fine.b.b, fine.c.b, fine.d.b), fine.mean.b, retention);
    float4 alpha = detailChannel(storedR.a, float4(fine.a.a, fine.b.a, fine.c.a, fine.d.a), fine.mean.a, retention);
    if (all(red == float4(storedR.r)) && all(green == float4(storedR.g))
        && all(blue == float4(storedR.b)) && all(alpha == float4(storedR.a))) return;
    r = storedR;
    child0 = float4(red.x, green.x, blue.x, alpha.x);
    child1 = float4(red.y, green.y, blue.y, alpha.y);
    child2 = float4(red.z, green.z, blue.z, alpha.z);
    child3 = float4(red.w, green.w, blue.w, alpha.w);
}

public float4 detailStoreVisibility(Texture2D<float4> visibility, int2 pixel)
{
    // A quarter-code bias preserves the byte under both truncation and nearest UNORM conversion.
    float code = round(visibility.Load(int3(pixel, 0)).r * 255.0);
    return float4((code + 0.25) / 255.0, 0.0, 0.0, 1.0);
}
