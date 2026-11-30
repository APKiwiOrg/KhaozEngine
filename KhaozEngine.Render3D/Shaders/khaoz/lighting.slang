module "khaoz.lighting";

import khaoz.litpacking;
import khaoz.watervolumes;

public struct PointLightRecord
{
    public float4 PosRadius;
    public float4 ColorIntensity;
    public float4 ShadowParams;
};

public PointLightRecord readPointLightRecord(ByteAddressBuffer lights, uint index)
{
    uint address = index * 48u;
    PointLightRecord light;
    light.PosRadius = asfloat(lights.Load4(address));
    light.ColorIntensity = asfloat(lights.Load4(address + 16u));
    light.ShadowParams = asfloat(lights.Load4(address + 32u));
    return light;
}

public void readPointLightClusterHeader(ByteAddressBuffer clusters, uint index, out uint count, out uint offset)
{
    uint header = pickPackedLane(clusters.Load4((index >> 2u) * 16u), index & 3u);
    count = header & 255u;
    offset = header >> 8u;
}

public int clusteredPointLightIndex(ByteAddressBuffer clusters, uint slot)
{
    return asint(pickPackedLane(clusters.Load4((864u + (slot >> 2u)) * 16u), slot & 3u));
}

public float3 indirectDiffuse(LitFrame frame, float3 N)
{
    if (frame.IndirectParams.x < 0.5) return frame.Ambient.rgb;
    float x = N.x, y = N.y, z = N.z;
    float3 e = frame.IrradianceSH[0].xyz * 0.282095
        + frame.IrradianceSH[1].xyz * (0.488603 * y) + frame.IrradianceSH[2].xyz * (0.488603 * z)
        + frame.IrradianceSH[3].xyz * (0.488603 * x) + frame.IrradianceSH[4].xyz * (1.092548 * x * z)
        + frame.IrradianceSH[5].xyz * (1.092548 * y * z) + frame.IrradianceSH[6].xyz * (0.315392 * (3.0 * y * y - 1.0))
        + frame.IrradianceSH[7].xyz * (1.092548 * x * y) + frame.IrradianceSH[8].xyz * (0.546274 * (x * x - z * z));
    return max(e, float3(0.0));
}

void pointShadowFace(float3 d, out float face, out float2 uv)
{
    float3 a = abs(d);
    float ma; float sc; float tc;
    if (a.x >= a.y && a.x >= a.z) {
        ma = a.x; face = d.x > 0.0 ? 0.0 : 1.0;
        sc = d.x > 0.0 ? -d.z : d.z; tc = -d.y;
    } else if (a.y >= a.z) {
        ma = a.y; face = d.y > 0.0 ? 2.0 : 3.0;
        sc = d.x; tc = d.y > 0.0 ? d.z : -d.z;
    } else {
        ma = a.z; face = d.z > 0.0 ? 4.0 : 5.0;
        sc = d.z > 0.0 ? d.x : -d.x; tc = -d.y;
    }
    uv = (float2(sc, tc) / max(ma, 1e-6)) * 0.5 + 0.5;
}

float pointShadowDepthAt(LitFrame frame, Texture2D<float4> atlas, SamplerState samp, float3 dir, float slot)
{
    float face; float2 uv;
    pointShadowFace(dir, face, uv);
    float2 texel = frame.PointShadowAtlas.xy;
    float2 cellSize = float2(1.0 / frame.PointShadowAtlas.w, 1.0 / max(frame.PointShadowAtlas.z, 1.0));
    float2 cellMin = float2(face, slot) * cellSize;
    float2 tap = clamp(cellMin + uv * cellSize, cellMin + texel * 0.5, cellMin + cellSize - texel * 0.5);

    return atlas.SampleLevel(samp, tap, 0.0).r;
}

float pointShadowDither(LitFrame frame, float3 worldPos)
{
    float3 w = frac(frac(worldPos * 0.0625) + frac(frame.RenderOrigin.xyz * 0.0625));
    return frac(sin(dot(w, float3(12.9898, 78.233, 37.719))) * 43758.5453);
}

float pointShadowBlockerSearch(LitFrame frame, Texture2D<float4> atlas, SamplerState samp, float3 dir, float3 tx, float3 ty, float slot,
                               float searchAngle, float d, float bias, float rotation) {
    float sum = 0.0; float hits = 0.0;
    for (int i = 0; i < 6; i++) {
        float3 t = dir;
        if (i > 0) {
            float a = rotation + float(i) * 1.2566371;
            float r = (i % 2 == 0) ? 0.55 : 1.0;
            t = normalize(dir + (tx * cos(a) + ty * sin(a)) * (searchAngle * r));
        }
        float stored = pointShadowDepthAt(frame, atlas, samp, t, slot);
        if (stored + bias < d) { sum += stored; hits += 1.0; }
    }
    return hits > 0.0 ? sum / hits : -1.0;
}

float pointShadowFilterDisc(LitFrame frame, Texture2D<float4> atlas, SamplerState samp, float3 dir, float3 tx, float3 ty, float slot,
                            float angle, float d, float bias, float rotation) {
    float lit = step(d, pointShadowDepthAt(frame, atlas, samp, dir, slot) + bias);
    for (int i = 0; i < 8; i++) {
        float a = rotation + float(i) * 0.7853982;
        float r = (i % 2 == 0) ? 0.6 : 1.0;
        float3 t = normalize(dir + (tx * cos(a) + ty * sin(a)) * (angle * r));
        lit += step(d, pointShadowDepthAt(frame, atlas, samp, t, slot) + bias);
    }
    return lit / 9.0;
}

float samplePointShadowSoft(LitFrame frame, Texture2D<float4> atlas, SamplerState samp, float3 toL, float dist, float radius, float ndlRaw,
                            float4 params, float3 worldPos) {
    if (dist <= 1e-4) return 1.0;
    float3 dir = -toL / max(dist, 1e-6);
    float d = dist / max(radius, 1e-6);
    float bias = params.y + params.z * (1.0 - ndlRaw);
    float lightSize = frame.PointShadowFilter.y;
    float texelAngle = 1.5707963 / max(frame.PointShadowFilter.w, 1.0);
    float maxAngle = frame.PointShadowFilter.z * texelAngle;

    float3 up = abs(dir.y) < 0.999 ? float3(0.0, 1.0, 0.0) : float3(1.0, 0.0, 0.0);
    float3 tx = normalize(cross(up, dir));
    float3 ty = cross(dir, tx);
    float rotation = pointShadowDither(frame, worldPos) * 6.2831853;

    float searchAngle = min(lightSize / max(dist, 1e-3), maxAngle);
    float blocker = pointShadowBlockerSearch(frame, atlas, samp, dir, tx, ty, params.x, searchAngle, d, bias, rotation);
    if (blocker < 0.0) return 1.0;

    float dBlocker = max(blocker * radius, 1e-3);
    float width = lightSize * max(dist - dBlocker, 0.0) / dBlocker;
    float angle = min(width / max(dist, 1e-3), maxAngle);
    return pointShadowFilterDisc(frame, atlas, samp, dir, tx, ty, params.x, angle, d, bias, rotation);
}

float samplePointShadowHard(LitFrame frame, Texture2D<float4> atlas, SamplerState samp, float3 toL, float dist, float radius, float ndlRaw, float4 params)
{
    float face; float2 uv;
    pointShadowFace(-toL, face, uv);
    float2 texel = frame.PointShadowAtlas.xy;
    float2 cellSize = float2(1.0 / frame.PointShadowAtlas.w, 1.0 / max(frame.PointShadowAtlas.z, 1.0));
    float2 cellMin = float2(face, params.x) * cellSize;
    float2 base = cellMin + uv * cellSize;
    float2 lo = cellMin + texel * 0.5;
    float2 hi = cellMin + cellSize - texel * 0.5;
    float d = dist / max(radius, 1e-6);
    float bias = params.y + params.z * (1.0 - ndlRaw);
    float lit = 0.0;
    for (int oy = 0; oy < 2; oy++) {
        for (int ox = 0; ox < 2; ox++) {
            float2 tap = clamp(base + (float2(float(ox), float(oy)) - 0.5) * texel, lo, hi);
            float stored = atlas.SampleLevel(samp, tap, 0.0).r;
            lit += step(d, stored + bias);
        }
    }
    return lit * 0.25;
}

float samplePointShadow(LitFrame frame, Texture2D<float4> atlas, SamplerState samp, float3 toL, float dist, float radius, float ndlRaw,
                        float4 params, float3 worldPos) {
    if (frame.PointShadowFilter.x < 0.5) return samplePointShadowHard(frame, atlas, samp, toL, dist, radius, ndlRaw, params);
    return samplePointShadowSoft(frame, atlas, samp, toL, dist, radius, ndlRaw, params, worldPos);
}

float pointShadowDepthAtFaceUv(Texture2D<float4> atlas, SamplerState samp, float face, float2 uv, float row, float4 shape)
{
    float2 cellSize = float2(1.0 / shape.w, 1.0 / max(shape.z, 1.0));
    float2 cellMin = float2(face, row) * cellSize;
    float2 tap = clamp(cellMin + uv * cellSize, cellMin + shape.xy * 0.5,
                     cellMin + cellSize - shape.xy * 0.5);
    return atlas.SampleLevel(samp, tap, 0.0).r;
}

float pointShadowCombinedDepthAt(LitFrame frame, Texture2D<float4> baseAtlas, Texture2D<float4> transientAtlas, SamplerState samp,
                                 float3 dir, float baseRow, float transientRow) {
    float face; float2 uv;
    pointShadowFace(dir, face, uv);
    float baseStored = pointShadowDepthAtFaceUv(baseAtlas, samp, face, uv, baseRow, frame.PointShadowAtlas);
    float transientStored = pointShadowDepthAtFaceUv(
        transientAtlas, samp, face, uv, transientRow, frame.PointShadowTransientAtlas);
    return min(baseStored, transientStored);
}

float pointShadowBlockerSearchCombined(LitFrame frame, Texture2D<float4> baseAtlas, Texture2D<float4> transientAtlas, SamplerState samp,
                                       float3 dir, float3 tx, float3 ty, float baseRow, float transientRow,
                                       float searchAngle, float d, float bias, float rotation) {
    float sum = 0.0; float hits = 0.0;
    for (int i = 0; i < 6; i++) {
        float3 t = dir;
        if (i > 0) {
            float a = rotation + float(i) * 1.2566371;
            float r = (i % 2 == 0) ? 0.55 : 1.0;
            t = normalize(dir + (tx * cos(a) + ty * sin(a)) * (searchAngle * r));
        }
        float stored = pointShadowCombinedDepthAt(frame, baseAtlas, transientAtlas, samp, t, baseRow, transientRow);
        if (stored + bias < d) { sum += stored; hits += 1.0; }
    }
    return hits > 0.0 ? sum / hits : -1.0;
}

float pointShadowFilterDiscCombined(LitFrame frame, Texture2D<float4> baseAtlas, Texture2D<float4> transientAtlas, SamplerState samp,
                                    float3 dir, float3 tx, float3 ty, float baseRow, float transientRow,
                                    float angle, float d, float bias, float rotation) {
    float lit = step(d, pointShadowCombinedDepthAt(frame, baseAtlas, transientAtlas, samp, dir, baseRow, transientRow) + bias);
    for (int i = 0; i < 8; i++) {
        float a = rotation + float(i) * 0.7853982;
        float r = (i % 2 == 0) ? 0.6 : 1.0;
        float3 t = normalize(dir + (tx * cos(a) + ty * sin(a)) * (angle * r));
        lit += step(d, pointShadowCombinedDepthAt(frame, baseAtlas, transientAtlas, samp, t, baseRow, transientRow) + bias);
    }
    return lit / 9.0;
}

float samplePointShadowHardCombined(LitFrame frame, Texture2D<float4> baseAtlas, Texture2D<float4> transientAtlas, SamplerState samp,
                                    float3 toL, float dist, float radius, float ndlRaw, float4 params) {
    float face; float2 uv;
    pointShadowFace(-toL, face, uv);
    float2 localTexel = float2(1.0 / max(frame.PointShadowFilter.w, 1.0));
    float d = dist / max(radius, 1e-6);
    float bias = params.y + params.z * (1.0 - ndlRaw);
    float lit = 0.0;
    for (int oy = 0; oy < 2; oy++) {
        for (int ox = 0; ox < 2; ox++) {
            float2 localTap = uv + (float2(float(ox), float(oy)) - 0.5) * localTexel;
            float baseStored = pointShadowDepthAtFaceUv(
                baseAtlas, samp, face, localTap, params.x, frame.PointShadowAtlas);
            float transientStored = pointShadowDepthAtFaceUv(
                transientAtlas, samp, face, localTap, params.w, frame.PointShadowTransientAtlas);
            lit += step(d, min(baseStored, transientStored) + bias);
        }
    }
    return lit * 0.25;
}

float samplePointShadowSoftCombined(LitFrame frame, Texture2D<float4> baseAtlas, Texture2D<float4> transientAtlas, SamplerState samp,
                                    float3 toL, float dist, float radius, float ndlRaw,
                                    float4 params, float3 worldPos) {
    if (dist <= 1e-4) return 1.0;
    float3 dir = -toL / max(dist, 1e-6);
    float d = dist / max(radius, 1e-6);
    float bias = params.y + params.z * (1.0 - ndlRaw);
    float lightSize = frame.PointShadowFilter.y;
    float texelAngle = 1.5707963 / max(frame.PointShadowFilter.w, 1.0);
    float maxAngle = frame.PointShadowFilter.z * texelAngle;

    float3 up = abs(dir.y) < 0.999 ? float3(0.0, 1.0, 0.0) : float3(1.0, 0.0, 0.0);
    float3 tx = normalize(cross(up, dir));
    float3 ty = cross(dir, tx);
    float rotation = pointShadowDither(frame, worldPos) * 6.2831853;

    float searchAngle = min(lightSize / max(dist, 1e-3), maxAngle);
    float blocker = pointShadowBlockerSearchCombined(frame, baseAtlas, transientAtlas, samp, dir, tx, ty,
        params.x, params.w, searchAngle, d, bias, rotation);
    if (blocker < 0.0) return 1.0;

    float dBlocker = max(blocker * radius, 1e-3);
    float width = lightSize * max(dist - dBlocker, 0.0) / dBlocker;
    float angle = min(width / max(dist, 1e-3), maxAngle);
    return pointShadowFilterDiscCombined(frame, baseAtlas, transientAtlas, samp, dir, tx, ty,
        params.x, params.w, angle, d, bias, rotation);
}

float samplePointShadowCombined(LitFrame frame, Texture2D<float4> baseAtlas, Texture2D<float4> transientAtlas, SamplerState samp,
                                float3 toL, float dist, float radius, float ndlRaw,
                                float4 params, float3 worldPos) {
    if (params.w < 0.0)
        return samplePointShadow(frame, baseAtlas, samp, toL, dist, radius, ndlRaw, params, worldPos);
    if (frame.PointShadowFilter.x < 0.5)
        return samplePointShadowHardCombined(frame, baseAtlas, transientAtlas, samp, toL, dist, radius, ndlRaw, params);
    return samplePointShadowSoftCombined(frame, baseAtlas, transientAtlas, samp, toL, dist, radius, ndlRaw, params, worldPos);
}

public void computeLighting(LitFrame frame, UnderwaterKey underwater, bool clusterValid, uint clusterIndex,
    ByteAddressBuffer pointLights, ByteAddressBuffer pointLightClusters,
    Texture2D<float4> pointAtlas, Texture2D<float4> pointTransientAtlas, SamplerState pointSamp,
                     float3 N, float3 worldPos, float specStrength, float specExp, float keyShadow,
                     out float3 diffuse, out float3 specColor) {
    float ndlKey  = max(dot(N, -normalize(frame.LightDir.xyz)), 0.0);
    float ndlFill = max(dot(N, -normalize(frame.FillDir.xyz)), 0.0);
    float bands = frame.Params.x;
    if (bands >= 1.0) { ndlKey = floor(ndlKey*bands+0.5)/bands; ndlFill = floor(ndlFill*bands+0.5)/bands; }

    float3 keyColor = frame.LightColor.rgb * underwater.transmittance;
    diffuse = keyColor*(ndlKey*keyShadow) + frame.FillColor.rgb*ndlFill;
    float3 V = normalize(frame.CameraPos.xyz - worldPos);
    float3 H = normalize(-normalize(frame.LightDir.xyz) + V);
    float spec = pow(max(dot(N,H),0.0), specExp) * specStrength * step(0.0001, ndlKey) * keyShadow;
    specColor = keyColor*spec;

    int npl = int(frame.Params.y);
    if (npl <= 0) return;

    bool fullPointLightFallback = !clusterValid;
    uint clusterCount = 0u;
    uint clusterOffset = 0u;
    if (!fullPointLightFallback) {
        readPointLightClusterHeader(pointLightClusters, clusterIndex, clusterCount, clusterOffset);
        if (clusterCount > 64u) fullPointLightFallback = true;
    }
    int candidateCount = fullPointLightFallback ? npl : int(clusterCount);
    for (int candidate = 0; candidate < candidateCount; candidate++) {
        int lightIndex = candidate;
        if (!fullPointLightFallback)
            lightIndex = clusteredPointLightIndex(pointLightClusters, clusterOffset + uint(candidate));
        if (lightIndex < 0 || lightIndex >= npl) continue;
        PointLightRecord pointLight = readPointLightRecord(pointLights, uint(lightIndex));
        float3 toL = pointLight.PosRadius.xyz - worldPos;
        float radius = pointLight.PosRadius.w;
        float distSquared = dot(toL, toL);
        if (distSquared >= radius * radius) continue;
        float dist = sqrt(distSquared);
        float3 L = (dist > 1e-4) ? toL / dist : float3(0.0);
        float ndl = max(dot(N, L), 0.0);

        float ndlRaw = ndl;
        if (bands >= 1.0) ndl = floor(ndl*bands+0.5)/bands;

        float f = clamp(1.0 - (dist*dist)/max(radius*radius, 1e-6), 0.0, 1.0);
        float att = f * f * pointLight.ColorIntensity.w;

        if (att > 0.0 && ndl > 0.0 && pointLight.ShadowParams.x >= 0.0)
            att *= samplePointShadowCombined(frame, pointAtlas, pointTransientAtlas, pointSamp, toL, dist, radius,
                                             ndlRaw, pointLight.ShadowParams, worldPos);
        float3 lc = pointLight.ColorIntensity.rgb;
        diffuse += lc * (ndl * att);
        float3 Hp = normalize(L + V);
        float sp = pow(max(dot(N,Hp),0.0), specExp) * specStrength * step(0.0001, ndl);
        specColor += lc * (sp * att);
    }
}
