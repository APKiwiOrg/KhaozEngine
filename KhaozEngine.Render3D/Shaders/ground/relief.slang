import khaoz.atmosphere;
import khaoz.ground;
import khaoz.litpacking;
import khaoz.motion;

#include "targets.slang"

static const int TileMaterialCount = 64;

struct TileGroundParameters
{
    float4 TintTiling[TileMaterialCount];
    float4 Misc;
    float4 Triplanar;
    float4 SteepBand[TileMaterialCount];
    float4 Surface[TileMaterialCount];
    float4 Blend[TileMaterialCount];
    float4 Relief;
};

[[vk::binding(0, 0)]] ConstantBuffer<LitFrame> U;
[[vk::binding(1, 0)]] ByteAddressBuffer PointLights;
[[vk::binding(2, 0)]] ByteAddressBuffer PointLightClusters;
[[vk::binding(3, 0)]] ConstantBuffer<AtmosphereParameters> Atmo;
[[vk::binding(4, 0)]] Texture2D<float4> SkyView;
[[vk::binding(5, 0)]] SamplerState SkySampler;
[[vk::binding(6, 0)]] ByteAddressBuffer WaterVolumes;
[[vk::binding(7, 0)]] Texture2D<float4> CausticMap;
[[vk::binding(8, 0)]] SamplerState CausticSampler;

[[vk::binding(0, 1)]] ConstantBuffer<TileGroundParameters> TileGroundParams;
[[vk::binding(1, 1)]] Texture2DArray<float4> AlbedoArray;
[[vk::binding(2, 1)]] Texture2DArray<float4> SurfaceArray;
[[vk::binding(3, 1)]] SamplerState Samp;
[[vk::binding(4, 1)]] Texture2D<float4> ShadowMap;
[[vk::binding(5, 1)]] SamplerState ShadowSamp;
[[vk::binding(6, 1)]] Texture2D<float4> PointShadowMap;
[[vk::binding(7, 1)]] Texture2D<float4> PointShadowTransientMap;

#ifdef KHAOZ_MOTION
[[vk::binding(0, 2)]] ConstantBuffer<MotionFrameParameters> MotionFrame;
#endif

#include "tileVertex.slang"

float4 tapAlbedo(int slot, float2 uv, float2 g0, float2 g1)
{
    return AlbedoArray.SampleGrad(Samp, float3(uv, float(slot)), g0, g1);
}

float4 tapSurface(int layer, float2 uv, float2 g0, float2 g1)
{
    return SurfaceArray.SampleGrad(Samp, float3(uv, float(layer)), g0, g1);
}

float3 safeNormalize(float3 v, float3 fallback)
{
    float l = dot(v, v);
    return l > 1e-12 ? v * rsqrt(l) : fallback;
}

uint reliefHash(int2 c)
{
    uint h = uint(c.x) * 0x8DA6B343u + uint(c.y) * 0xD8163841u;
    h ^= h >> 16;
    h *= 0x7FEB352Du;
    h ^= h >> 15;
    h *= 0x846CA68Bu;
    h ^= h >> 16;
    return h;
}

float reliefUnit(uint h) { return float(h >> 8) * (1.0 / 16777216.0); }

float reliefValueNoise(float2 p)
{
    float2 i = floor(p);
    float2 f = p - i;
    float2 u = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
    int2 c = int2(i);
    float v00 = reliefUnit(reliefHash(c));
    float v10 = reliefUnit(reliefHash(c + int2(1, 0)));
    float v01 = reliefUnit(reliefHash(c + int2(0, 1)));
    float v11 = reliefUnit(reliefHash(c + int2(1, 1)));
    return lerp(lerp(v00, v10, u.x), lerp(v01, v11, u.x), u.y) * 2.0 - 1.0;
}

float breakupNoise(float2 xz)
{
    float2 p = xz * TileGroundParams.Relief.z;
    return 0.65 * reliefValueNoise(p) + 0.35 * reliefValueNoise(p * 2.9 + float2(17.3, -9.1));
}

float3 reliefNormal(float3 nTS, float3 T, float3 B, float3 N)
{
    float3 t = T - N * dot(N, T);
    float tl = dot(t, t);
    if (tl < 1e-6) { return N; }
    t *= rsqrt(tl);
    float3 b = B - N * dot(N, B) - t * dot(t, B);
    float bl = dot(b, b);
    if (bl < 1e-6) { return N; }
    b *= rsqrt(bl);
    return safeNormalize(t * nTS.x + b * nTS.y + N * nTS.z, N);
}

void projectionTaps(int sl, int surfaceLayer, float2 uv, float2 g0, float2 g1, float3 T, float3 B, float3 N,
                    out float4 albedoHeight, out float3 normal, out float rough)
{
    albedoHeight = tapAlbedo(sl, uv, g0, g1);
    normal = N;
    rough = 0.5;
    if (surfaceLayer >= 0)
    {
        float4 s = tapSurface(surfaceLayer, uv, g0, g1);
        if (TileGroundParams.Surface[sl].y > 0.5) { normal = reliefNormal(s.rgb * 2.0 - 1.0, T, B, N); }
        if (TileGroundParams.Surface[sl].z > 0.5) { rough = s.a; }
    }
}

#ifdef KHAOZ_TILEGROUND_RELIEF_HEX
float2 hexTurn(float2 v, float2 cs)
{
    return float2(cs.x * v.x + cs.y * v.y, -cs.y * v.x + cs.x * v.y);
}

void hexTap(int sl, int surfaceLayer, int2 v, float bw, float2 uv, float2 g0, float2 g1, float3 N, bool rotate,
            inout float4 albedoHeight, inout float3 normal, inout float rough, inout float weight)
{
    float2 centre = float2(float(v.x) + 0.5 * float(v.y), 0.8660254 * float(v.y)) / TileGroundParams.Relief.w;
    float2 offset = float2(reliefUnit(reliefHash(v)), reliefUnit(reliefHash(v + int2(1291, 3307))));
    float angle = rotate ? 6.28318531 * reliefUnit(reliefHash(v + int2(-457, 9173))) : 0.0;
    float2 cs = float2(cos(angle), sin(angle));
    float2 tuv = centre + hexTurn(uv - centre, cs) + offset;
    float2 t0 = hexTurn(g0, cs), t1 = hexTurn(g1, cs);
    float4 a = tapAlbedo(sl, tuv, t0, t1);
    float bias = TileGroundParams.Blend[sl].x > 0.5 ? exp(4.0 * a.a) : lerp(1.0, dot(a.rgb, float3(0.299, 0.587, 0.114)), 0.6);
    // Clamped first: a barycentric weight can land a rounding error below 0, and pow of a negative is undefined.
    float w = bias * pow(max(bw, 0.0), 7.0);
    albedoHeight += w * a;
    weight += w;
    float3 n = N;
    float r = 0.5;
    if (surfaceLayer >= 0)
    {
        float4 sf = tapSurface(surfaceLayer, tuv, t0, t1);
        if (TileGroundParams.Surface[sl].y > 0.5)
        {
            float3 nTS = sf.rgb * 2.0 - 1.0;
            // The normal map Y axis opposes texture V, so the same rotation turns the normal back.
            nTS.xy = hexTurn(nTS.xy, cs);
            n = reliefNormal(nTS, float3(1.0, 0.0, 0.0), float3(0.0, 0.0, -1.0), N);
        }
        if (TileGroundParams.Surface[sl].z > 0.5) { r = sf.a; }
    }
    normal += w * n;
    rough += w * r;
}

void hexTaps(int sl, int surfaceLayer, float2 uv, float2 g0, float2 g1, float3 N, bool rotate,
             out float4 albedoHeight, out float3 normal, out float rough)
{
    // The three triangle vertices are the hex centres covering this point.
    float2 st = uv * TileGroundParams.Relief.w;
    float2 skewed = float2(st.x - 0.57735027 * st.y, 1.15470054 * st.y);
    float2 cell = floor(skewed);
    float3 f = float3(skewed - cell, 0.0);
    f.z = 1.0 - f.x - f.y;
    float s = step(0.0, -f.z);
    float s2 = 2.0 * s - 1.0;
    int2 base = int2(cell);
    int si = int(s);
    albedoHeight = float4(0.0);
    normal = float3(0.0);
    rough = 0.0;
    float weight = 0.0;
    hexTap(sl, surfaceLayer, base + int2(si, si), -f.z * s2, uv, g0, g1, N, rotate, albedoHeight, normal, rough, weight);
    hexTap(sl, surfaceLayer, base + int2(si, 1 - si), s - f.y * s2, uv, g0, g1, N, rotate, albedoHeight, normal, rough, weight);
    hexTap(sl, surfaceLayer, base + int2(1 - si, si), s - f.x * s2, uv, g0, g1, N, rotate, albedoHeight, normal, rough, weight);
    float inv = 1.0 / max(weight, 1e-6);
    albedoHeight *= inv;
    normal = safeNormalize(normal, N);
    rough *= inv;
}

#endif

void topTaps(int sl, int surfaceLayer, float2 uv, float2 g0, float2 g1, float3 N,
             out float4 albedoHeight, out float3 normal, out float rough)
{
#ifdef KHAOZ_TILEGROUND_RELIEF_HEX
    if (TileGroundParams.Surface[sl].w > 0.5)
    {
        hexTaps(sl, surfaceLayer, uv, g0, g1, N, TileGroundParams.Surface[sl].w > 1.5, albedoHeight, normal, rough);
        return;
    }
#endif
    projectionTaps(sl, surfaceLayer, uv, g0, g1, float3(1.0, 0.0, 0.0), float3(0.0, 0.0, -1.0), N,
                   albedoHeight, normal, rough);
}

void reliefMaterial(int sl, float3 wpAbs, float3 dWx, float3 dWy, float3 tw, bool tri, float3 N,
                    out float4 albedoHeight, out float3 normal, out float rough)
{
    float tile = TileGroundParams.TintTiling[sl].w;
    int surfaceLayer = int(TileGroundParams.Surface[sl].x + 0.5) - 1;
    if (!tri)
    {
        topTaps(sl, surfaceLayer, wpAbs.xz * tile, dWx.xz * tile, dWy.xz * tile, N, albedoHeight, normal, rough);
    } else {
        albedoHeight = float4(0.0);
        float3 nsum = float3(0.0);
        rough = 0.0;
        float4 a; float3 n; float r;
        if (tw.y > 0.0)
        {
            topTaps(sl, surfaceLayer, wpAbs.xz * tile, dWx.xz * tile, dWy.xz * tile, N, a, n, r);
            albedoHeight += tw.y * a; nsum += tw.y * n; rough += tw.y * r;
        }
        if (tw.x > 0.0)
        {
            projectionTaps(sl, surfaceLayer, float2(wpAbs.z, -wpAbs.y) * tile, float2(dWx.z, -dWx.y) * tile,
                           float2(dWy.z, -dWy.y) * tile, float3(0.0, 0.0, 1.0), float3(0.0, 1.0, 0.0), N, a, n, r);
            albedoHeight += tw.x * a; nsum += tw.x * n; rough += tw.x * r;
        }
        if (tw.z > 0.0)
        {
            projectionTaps(sl, surfaceLayer, float2(wpAbs.x, -wpAbs.y) * tile, float2(dWx.x, -dWx.y) * tile,
                           float2(dWy.x, -dWy.y) * tile, float3(1.0, 0.0, 0.0), float3(0.0, 1.0, 0.0), N, a, n, r);
            albedoHeight += tw.z * a; nsum += tw.z * n; rough += tw.z * r;
        }
        normal = safeNormalize(nsum, N);
    }
    albedoHeight.rgb *= TileGroundParams.TintTiling[sl].xyz;
}

void reliefRole(int sl, float3 wpAbs, float3 dWx, float3 dWy, float3 tw, bool tri, float ny, int maxSlot, float3 N,
                out float4 albedoHeight, out float3 normal, out float rough)
{
    reliefMaterial(sl, wpAbs, dWx, dWy, tw, tri, N, albedoHeight, normal, rough);
    float4 sb = TileGroundParams.SteepBand[sl];
    if (sb.x > 0.5)
    {
        float s = 1.0 - smoothstep(sb.y, sb.z, ny);
        if (s > 0.0)
        {
            float4 ca; float3 cn; float cr;
            reliefMaterial(clamp(int(sb.x - 0.5), 0, maxSlot), wpAbs, dWx, dWy, tw, tri, N, ca, cn, cr);
            albedoHeight.rgb = lerp(albedoHeight.rgb, ca.rgb, s);
            normal = safeNormalize(lerp(normal, cn, s), N);
            rough = lerp(rough, cr, s);
        }
    }
}
[shader("fragment")]
GroundTargets fragmentMain(TileGroundVaryings input)
{
    GroundProjection projection = groundProjection(U, input.worldPos);
    float3 Ngeo = normalize(input.normal);
    float3 wpAbs = projection.absolutePosition;
    int maxSlot = min(TileMaterialCount - 1, max(0, int(TileGroundParams.Misc.y + 0.5) - 1));
    int overlaySlot = clamp(int(input.overlaySlot.x - 0.5), 0, maxSlot);

    // Feather breakup warps inward and keeps the boundary and full overlay fixed.
    float4 corners = input.weights;
    float wsum = corners.x + corners.y + corners.z + corners.w;
    float overlayWeight = input.overlaySlot.x > 0.5 ? clamp(1.0 - wsum, 0.0, 1.0) : 0.0;
    float breakup = input.overlaySlot.x > 0.5 ? TileGroundParams.Blend[overlaySlot].z : 0.0;
    if (breakup > 0.0 && overlayWeight > 0.0 && overlayWeight < 1.0)
    {
        float m = smoothstep(0.2, 0.8, 0.5 + 0.5 * breakupNoise(wpAbs.xz));
        float warped = exp2(log2(overlayWeight) * (1.0 + 6.0 * breakup * m));
        float underlayScale = (1.0 - warped) / (1.0 - overlayWeight);
        corners *= underlayScale;
        wsum = corners.x + corners.y + corners.z + corners.w;
        overlayWeight = warped;
    }
    if (input.overlaySlot.x > 0.5) { wsum = max(1.0, wsum); }
    corners = wsum > 1e-5 ? corners / wsum : float4(1.0, 0.0, 0.0, 0.0);
    // A dynamically indexed local array can spill to stack memory on some backends.
    int4 sq = int4(clamp(int(input.slots.x + 0.5), 0, maxSlot), clamp(int(input.slots.y + 0.5), 0, maxSlot),
                     clamp(int(input.slots.z + 0.5), 0, maxSlot), clamp(int(input.slots.w + 0.5), 0, maxSlot));
    int s4 = overlaySlot;
    float4 wq = float4(corners.x > 0.001 ? corners.x : 0.0, corners.y > 0.001 ? corners.y : 0.0,
        corners.z > 0.001 ? corners.z : 0.0, corners.w > 0.001 ? corners.w : 0.0);
    float w4 = overlayWeight > 0.001 ? overlayWeight : 0.0;

    float ny = abs(Ngeo.y);
    float triFade = 1.0 - smoothstep(TileGroundParams.Triplanar.y, TileGroundParams.Triplanar.x, ny);
    bool tri = triFade > 0.0;
    float3 tw = float3(0.0, 1.0, 0.0);
    if (tri)
    {
        float3 b = triplanarWeights(Ngeo, TileGroundParams.Triplanar.z);
        tw = float3(b.x * triFade, lerp(1.0, b.y, triFade), b.z * triFade);
        if (tw.x <= 0.001) { tw.x = 0.0; }
        if (tw.y <= 0.001) { tw.y = 0.0; }
        if (tw.z <= 0.001) { tw.z = 0.0; }
        tw /= tw.x + tw.y + tw.z;
    }

    // The first active role for each slot takes the combined weight of that material.
    float4 c0 = float4(0.0), c1 = float4(0.0), c2 = float4(0.0), c3 = float4(0.0), c4 = float4(0.0);
    float3 n0 = Ngeo, n1 = Ngeo, n2 = Ngeo, n3 = Ngeo, n4 = Ngeo;
    float r0 = 0.5, r1 = 0.5, r2 = 0.5, r3 = 0.5, r4 = 0.5;
    float g0 = 0.0, g1 = 0.0, g2 = 0.0, g3 = 0.0, g4 = 0.0;
    for (int L = 0; L < 5; L++)
    {
        int sl = L < 4 ? sq[L] : s4;
        float wl = L < 4 ? wq[L] : w4;
        if (wl <= 0.0) { continue; }
        bool first = true;
        for (int Q = 0; Q < L; Q++)
        {
            if (wq[Q] > 0.0 && sq[Q] == sl) { first = false; }
        }
        if (!first) { continue; }
        float g = dot(float4(sq == int4(sl)), wq) + (s4 == sl ? w4 : 0.0);
        float4 c; float3 n; float r;
        reliefRole(sl, wpAbs, projection.dx, projection.dy, tw, tri, ny, maxSlot, Ngeo, c, n, r);
        if (L == 0) { c0 = c; n0 = n; r0 = r; g0 = g; }
        else if (L == 1) { c1 = c; n1 = n; r1 = r; g1 = g; }
        else if (L == 2) { c2 = c; n2 = n; r2 = r; g2 = g; }
        else if (L == 3) { c3 = c; n3 = n; r3 = r; g3 = g; }
        else { c4 = c; n4 = n; r4 = r; g4 = g; }
    }

    // Map-less materials enter the height softmax as one group, keeping their linear split.
    bool4 mq = bool4(g0 > 0.0 && TileGroundParams.Blend[sq.x].x > 0.5, g1 > 0.0 && TileGroundParams.Blend[sq.y].x > 0.5,
                     g2 > 0.0 && TileGroundParams.Blend[sq.z].x > 0.5, g3 > 0.0 && TileGroundParams.Blend[sq.w].x > 0.5);
    bool m4 = g4 > 0.0 && TileGroundParams.Blend[s4].x > 0.5;
    float4 gq = float4(g0, g1, g2, g3);
    float4 mapped = float4(mq);
    float wMapped = dot(mapped, gq) + (m4 ? g4 : 0.0);
    float4 Rq = gq;
    float R4 = g4;
    if (wMapped > 0.0)
    {
        float wFlat = dot(float4(1.0) - mapped, gq) + (m4 ? 0.0 : g4);
        float4 sharpq = float4(TileGroundParams.Blend[sq.x].y, TileGroundParams.Blend[sq.y].y, TileGroundParams.Blend[sq.z].y, TileGroundParams.Blend[sq.w].y);
        float sharp = (dot(mapped * gq, sharpq) + (m4 ? g4 * TileGroundParams.Blend[s4].y : 0.0)) / wMapped;
        const float none = -3.0e38;
        float flatLogit = wFlat > 0.0 ? log(wFlat) + TileGroundParams.Relief.x * TileGroundParams.Relief.y : none;
        float4 hq = float4(c0.a, c1.a, c2.a, c3.a);
        float4 lq = float4(mq.x ? log(g0) + TileGroundParams.Relief.x * hq.x : none, mq.y ? log(g1) + TileGroundParams.Relief.x * hq.y : none,
                       mq.z ? log(g2) + TileGroundParams.Relief.x * hq.z : none, mq.w ? log(g3) + TileGroundParams.Relief.x * hq.w : none);
        float l4 = m4 ? log(g4) + TileGroundParams.Relief.x * c4.a : none;
        float top = max(max(max(lq.x, lq.y), max(lq.z, lq.w)), max(l4, flatLogit));
        // The largest logit contributes exp(0) = 1, so the sum is never below 1.
        float4 eq = mapped * exp(sharp * (max(lq, float4(top - 80.0)) - top));
        float e4 = m4 ? exp(sharp * (l4 - top)) : 0.0;
        float flatShare = wFlat > 0.0 ? exp(sharp * (flatLogit - top)) : 0.0;
        float total = flatShare + eq.x + eq.y + eq.z + eq.w + e4;
        float flatScale = wFlat > 0.0 ? flatShare / (total * wFlat) : 0.0;
        Rq = lerp(gq * flatScale, eq / total, mapped);
        R4 = m4 ? e4 / total : g4 * flatScale;
    }

    float3 albedo = Rq.x * c0.rgb + Rq.y * c1.rgb + Rq.z * c2.rgb + Rq.w * c3.rgb + R4 * c4.rgb;
    albedo *= input.jitter.x * input.tint.rgb;
    float3 N = safeNormalize(Rq.x * n0 + Rq.y * n1 + Rq.z * n2 + Rq.w * n3 + R4 * n4, Ngeo);
    // Normalize after the weight cutoff so map-less roughness stays at 0.5.
    float weightSum = Rq.x + Rq.y + Rq.z + Rq.w + R4;
    float rough = weightSum > 0.0
        ? (Rq.x * r0 + Rq.y * r1 + Rq.z * r2 + Rq.w * r3 + R4 * r4) / weightSum : 0.5;

    // At neutral roughness both Blinn-Phong parameters match the albedo-only route.
    float specStrength = TileGroundParams.Misc.x * 2.0 * (1.0 - rough);
    float specExp = lerp(48.0, 8.0, rough);
    float visibility;
    float3 ambient;
    float3 lit = lightGround(U, Atmo, input.worldPos, input.position.xy, Ngeo, N, albedo,
        input.emissive.rgb, specStrength, specExp, PointLights, PointLightClusters, WaterVolumes, CausticMap,
        CausticSampler, ShadowMap, PointShadowMap, PointShadowTransientMap, ShadowSamp, SkyView, SkySampler,
        visibility, ambient, true);
    GroundTargets output;
    output.colour = float4(lit, 1.0);
    output.normal = float4(Ngeo * 0.5 + 0.5, 1.0);
    output.depth = float4(input.position.zzz, 1.0);
#ifdef KHAOZ_MOTION
    output.motion = modelMotion(input.currentClip, input.previousClip);
#endif
#if KHAOZ_VISIBILITY_SLOT > 0
    output.visibility = visibility;
#endif
#if KHAOZ_AMBIENT_SLOT > 0
    output.ambient = float4(ambient, 1.0);
#endif
    return output;
}
