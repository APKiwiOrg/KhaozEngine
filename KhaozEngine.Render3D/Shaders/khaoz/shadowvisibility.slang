module "khaoz.shadowvisibility";

import khaoz.litpacking;
import khaoz.watervolumes;
import khaoz.atmosphere;

// Keep the final negation in the wrappers so the model HLSL and MSL retain their existing lowering.
[ForceInline]
public bool projectCascadeOutsideBounds(float4 lightClip, float margin, out float2 uv, out float z)
{
    float3 projected = lightClip.xyz / lightClip.w;
    uv = projected.xy * 0.5 + 0.5;
    uv.y = 1.0 - uv.y;
    z = projected.z;
    return uv.x < margin || uv.x > 1.0 - margin || uv.y < margin || uv.y > 1.0 - margin || z < 0.0 || z > 1.0;
}

public bool projectCascade(LitFrame frame, int cascade, float3 worldPos, float3 normal,
    float slopeSin, float margin, out float2 uv, out float z)
{
    float3 samplePos = worldPos + normal * (frame.ShadowNormalOffsets[cascade] * slopeSin);
    float4 lightClip = mul(frame.ShadowMat[cascade], float4(samplePos, 1.0));
    uv = float2(0.0);
    z = 0.0;
    if (lightClip.w <= 0.0) return false;
    return !projectCascadeOutsideBounds(lightClip, margin, uv, z);
}

// Compare each point tap before applying the folded bilinear 3x3 weights.
public float pcfCascade(Texture2D<float4> shadowAtlas, SamplerState shadowSamp, int cascade, int count, float2 uv, float depth, float texelStep)
{
    float atlasScaleX = 1.0 / float(count);
    float atlasBiasX = float(cascade) * atlasScaleX;
    float halfTexel = texelStep * 0.5;
    float2 texel = uv / texelStep - float2(0.5);
    float2 base = floor(texel);
    float2 f = texel - base;
    float4 wx = float4(1.0 - f.x, 1.0, 1.0, f.x);
    float4 wy = float4(1.0 - f.y, 1.0, 1.0, f.y);
    float lit = 0.0;
    for (int y = 0; y < 4; y++) {
        for (int x = 0; x < 4; x++) {

            float2 luv = (base + float2(float(x), float(y)) - float2(0.5)) * texelStep;
            luv = clamp(luv, float2(halfTexel), float2(1.0 - halfTexel));
            float2 auv = float2(luv.x * atlasScaleX + atlasBiasX, luv.y);
            float d = shadowAtlas.SampleLevel(shadowSamp, auv, 0.0).r;
            lit += ((depth <= d) ? 1.0 : 0.0) * wx[x] * wy[y];
        }
    }
    return lit / 9.0;
}

float underwaterKernelRadius(LitFrame frame, UnderwaterKey key, int cascade)
{
    float4x4 m = frame.ShadowMat[cascade];
    float3 rowX = m[0].xyz;
    float texelsPerMetre = length(rowX) / (2.0 * frame.ShadowParams2.x);
    return min(8.0, 1.0 + key.pathLength * key.penumbraPerMetre * texelsPerMetre);
}

float underwaterKernelNoise(float2 pixel)
{
    return frac(52.9829189 * frac(dot(pixel, float2(0.06711056, 0.00583715))));
}

float2x2 underwaterKernelRotation(float radiusTexels, float2 pixel)
{
    float amount = clamp(radiusTexels - 1.0, 0.0, 1.0);
    float angle = (underwaterKernelNoise(pixel) - 0.5) * 6.28318530718 * amount;
    float c = cos(angle), s = sin(angle);
    return float2x2(c, -s, s, c);
}

float2 underwaterKernelJitter(float radiusTexels, float2 pixel)
{
    float2 noise = float2(underwaterKernelNoise(pixel + float2(19.0, 47.0)),
                      underwaterKernelNoise(pixel + float2(73.0, 11.0)));
    return (noise - float2(0.5)) * (0.5 * clamp(radiusTexels - 1.0, 0.0, 1.0));
}

static const float2 UnderwaterKernelPattern[16] =
{
    float2(-0.53033009, -0.53033009), float2(-0.19411428, -0.72444437),
    float2( 0.19411428, -0.72444437), float2( 0.53033009, -0.53033009),
    float2(-0.72444437, -0.19411428), float2(-0.17677670, -0.17677670),
    float2( 0.17677670, -0.17677670), float2( 0.72444437, -0.19411428),
    float2(-0.72444437,  0.19411428), float2(-0.17677670,  0.17677670),
    float2( 0.17677670,  0.17677670), float2( 0.72444437,  0.19411428),
    float2(-0.53033009,  0.53033009), float2(-0.19411428,  0.72444437),
    float2( 0.19411428,  0.72444437), float2( 0.53033009,  0.53033009) };

public float filterKeyShadowWidened(LitFrame frame, Texture2D<float4> shadowAtlas, SamplerState shadowSamp, float2 uv, float depth, int cascade, float radiusTexels, float2 pixel)
{
    int count = int(frame.ShadowParams.x + 0.5);
    float stepSize = frame.ShadowParams2.x;
    float radius = clamp(radiusTexels, 1.0, 8.0);
    if (radius <= 1.0)
        return pcfCascade(shadowAtlas, shadowSamp, cascade, count, uv, depth, stepSize);
    float2 texel = uv / stepSize - float2(0.5);
    float2 base = floor(texel);
    float2 f = texel - base;
    float4 wx = float4(1.0 - f.x, 1.0, 1.0, f.x);
    float4 wy = float4(1.0 - f.y, 1.0, 1.0, f.y);
    float widening = clamp(radius - 1.0, 0.0, 1.0);
    float2x2 rotation = underwaterKernelRotation(radius, pixel);
    float2 jitter = underwaterKernelJitter(radius, pixel);
    float4x4 m = frame.ShadowMat[cascade];
    float3 rowX = m[0].xyz;
    float3 rowY = m[1].xyz;
    float3 rowZ = m[2].xyz;
    float3 worldYPerClip = float3(rowX.y / dot(rowX, rowX), rowY.y / dot(rowY, rowY),
                             rowZ.y / dot(rowZ, rowZ));
    float lit = 0.0;
    for (int y = 0; y < 4; y++) {
        for (int x = 0; x < 4; x++) {
            float2 offset = float2(float(x), float(y)) - float2(1.0) - f;
            float2 spread = mul(rotation, lerp(offset, UnderwaterKernelPattern[y * 4 + x] * radius, widening)) + jitter;
            float2 luv = (floor(uv / stepSize + spread) + float2(0.5)) * stepSize;
            luv = clamp(luv, float2(stepSize * 0.5), float2(1.0 - stepSize * 0.5));
            float2 dryUv = (base + float2(float(x), float(y)) - float2(0.5)) * stepSize;
            dryUv = clamp(dryUv, float2(stepSize * 0.5), float2(1.0 - stepSize * 0.5));
            float2 atlasUv = float2((float(cascade) + luv.x) / float(count), luv.y);
            float stored = shadowAtlas.SampleLevel(shadowSamp, atlasUv, 0.0).r;

            float heightDifference = dot(worldYPerClip,
                float3((luv - dryUv) * float2(2.0, -2.0), stored - depth));
            bool tapLit = heightDifference == 0.0 ? depth <= stored
                : rowZ.y > 0.0 ? heightDifference > 0.0 : heightDifference < 0.0;
            float weight = lerp(wx[x] * wy[y] / 9.0, 1.0 / 16.0, widening);
            lit += (stored >= 1.0 || tapLit ? 1.0 : 0.0) * weight;
        }
    }
    return lit;
}

float2 underwaterMarchOffset(LitFrame frame, UnderwaterKey key, int cascade, int slice, float2 pixel)
{
    float radius = underwaterKernelRadius(frame, key, cascade);
    float2 quadrant = float2((slice & 1) == 0 ? -1.0 : 1.0, (slice & 2) == 0 ? -1.0 : 1.0);
    return (mul(underwaterKernelRotation(radius, pixel), quadrant * (0.53033009 * (radius - 1.0)))
        + underwaterKernelJitter(radius, pixel)) * frame.ShadowParams2.x;
}

float underwaterSliceAtCascade(LitFrame frame, Texture2D<float4> shadowAtlas, SamplerState shadowSamp, int cascade, int count, float3 endPos, float3 Ngeo, float slopeSin,
                              float surfaceY, float startDepth, float endDepth, float endBias,
                              float2 uv, float z, float2 tapOffset, bool finalSlice) {
    float stepSize = frame.ShadowParams2.x;
    float2 tapUv = (floor((uv + tapOffset) / stepSize) + float2(0.5)) * stepSize;
    tapUv = clamp(tapUv, float2(stepSize * 0.5), float2(1.0 - stepSize * 0.5));
    float2 atlasUv = float2((float(cascade) + tapUv.x) / float(count), tapUv.y);
    float stored = shadowAtlas.SampleLevel(shadowSamp, atlasUv, 0.0).r;

    float4x4 m = frame.ShadowMat[cascade];
    float3 rowX = m[0].xyz;
    float3 rowY = m[1].xyz;
    float3 rowZ = m[2].xyz;
    float3 worldPerClipX = rowX / dot(rowX, rowX);
    float3 worldPerClipY = rowY / dot(rowY, rowY);
    float3 worldPerClipZ = rowZ / dot(rowZ, rowZ);
    float2 snapClip = (tapUv - uv) * float2(2.0, -2.0);
    float3 tapDisplacement = worldPerClipX * snapClip.x + worldPerClipY * snapClip.y;
    float normalY = Ngeo.y * frame.ShadowNormalOffsets[cascade] * slopeSin;
    float endY = endPos.y + normalY;
    float tapEndY = endY + tapDisplacement.y;

    float storedY = tapEndY + (stored - z) * worldPerClipZ.y;

    float bandEndY = worldPerClipZ.y == 0.0 ? tapEndY : surfaceY - endDepth;
    float startY = worldPerClipZ.y == 0.0 ? tapEndY + (endDepth - startDepth) : surfaceY - startDepth;
    bool beforeEnd;
    if (finalSlice) {

        float planeSlope = dot(Ngeo, worldPerClipZ);
        float planeDistance = dot(Ngeo, tapDisplacement) + (stored - z + endBias) * planeSlope;
        beforeEnd = planeSlope < 0.0 ? planeDistance > 0.0
            : planeSlope > 0.0 ? planeDistance < 0.0 : stored < z - endBias;
    } else {
        beforeEnd = storedY >= bandEndY && (worldPerClipZ.y != 0.0 || stored < z);
    }
    bool occluded = stored < 1.0 && storedY < surfaceY && storedY <= startY && beforeEnd;
    return occluded ? 0.0 : 1.0;
}

float underwaterSubmergedOcclusion(LitFrame frame, Texture2D<float4> shadowAtlas, SamplerState shadowSamp,
    UnderwaterKey key, float3 renderPos, float3 Ngeo, float ndl, float2 pixel) {
    if (!key.submerged || key.depth <= 0.0) return 1.0;
    int count = int(frame.ShadowParams.x + 0.5);
    float margin = frame.ShadowParams2.x * 2.0;
    float slopeSin = sqrt(max(0.0, 1.0 - ndl * ndl));
    float receiverBias = frame.ShadowParams.z + frame.ShadowParams.w * clamp(1.0 - ndl, 0.0, 1.0);

    const int sliceCount = 4;
    float jitter = frac(52.9829189 * frac(dot(pixel, float2(0.06711056, 0.00583715)))) - 0.5;
    float start = 0.0;
    float visibility = 1.0;
    for (int slice = 0; slice < sliceCount; slice++) {
        bool last = slice == sliceCount - 1;
        float end = last ? 1.0 : (float(slice + 1) + jitter) / float(sliceCount);
        float3 endPos = lerp(key.entry, renderPos, end);
        float endBias = last ? receiverBias : 0.0;
        int selected = -1;
        float2 uv = float2(0.0); float z = 0.0;
        for (int cascade = 0; cascade < 4; cascade++) {
            if (cascade >= count) break;
            if (!projectCascade(frame, cascade, endPos, Ngeo, slopeSin, margin, uv, z)) continue;
            selected = cascade;
            break;
        }
        if (selected >= 0) {
            float lit = underwaterSliceAtCascade(frame, shadowAtlas, shadowSamp, selected, count, endPos, Ngeo, slopeSin, key.entry.y,
                start * key.depth, end * key.depth, endBias, uv, z,
                underwaterMarchOffset(frame, key, selected, slice, pixel), last);
            float edge = min(min(uv.x, 1.0 - uv.x), min(uv.y, 1.0 - uv.y));
            if (selected < count - 1 && frame.ShadowParams2.w > 0.0 && edge < frame.ShadowParams2.w) {
                float2 uv2; float z2;
                if (projectCascade(frame, selected + 1, endPos, Ngeo, slopeSin, margin, uv2, z2)) {
                    float lit2 = underwaterSliceAtCascade(frame, shadowAtlas, shadowSamp, selected + 1, count, endPos, Ngeo, slopeSin,
                        key.entry.y, start * key.depth, end * key.depth, endBias, uv2, z2,
                        underwaterMarchOffset(frame, key, selected + 1, slice, pixel), last);
                    lit = lerp(lit2, lit, smoothstep(0.0, frame.ShadowParams2.w, edge));
                }
            }
            visibility *= lit;
        }
        start = end;
    }

    for (int cascade = 0; cascade < 4; cascade++) {
        if (cascade >= count) break;
        float2 uv; float z;
        if (!projectCascade(frame, cascade, renderPos, Ngeo, slopeSin, margin, uv, z)) continue;
        if (cascade < count - 1) return visibility;
        float edge = min(min(uv.x, 1.0 - uv.x), min(uv.y, 1.0 - uv.y));
        return lerp(1.0, visibility, smoothstep(0.0, frame.ShadowParams2.z, edge));
    }
    return 1.0;
}

public float sampleKeyShadow(LitFrame frame, Texture2D<float4> shadowAtlas, SamplerState shadowSamp,
    UnderwaterKey underwater, float3 worldPos, float3 Ngeo, float ndl, float2 pixel) {
    float3 shadowPos = underwater.entry;
    float strength = frame.ShadowParams.y;
    if (strength <= 0.0) return 1.0;
    float submergedLit = underwaterSubmergedOcclusion(frame, shadowAtlas, shadowSamp, underwater, worldPos, Ngeo, ndl, pixel);
    int count = int(frame.ShadowParams.x + 0.5);
    float texelStep = frame.ShadowParams2.x;
    float slopeSin = sqrt(max(0.0, 1.0 - ndl * ndl));
    float slope = clamp(1.0 - ndl, 0.0, 1.0);
    float bias = frame.ShadowParams.z + frame.ShadowParams.w * slope;
    float margin = texelStep * 2.0;

    int sel = -1; float2 selUv = float2(0.0); float selZ = 0.0;
    for (int i = 0; i < 4; i++) {
        if (i >= count) break;
        float2 uv; float z;
        if (!projectCascade(frame, i, shadowPos, Ngeo, slopeSin, margin, uv, z)) continue;
        sel = i; selUv = uv; selZ = z; break;
    }
    if (sel < 0) return lerp(1.0, submergedLit, strength);

    float lit = underwater.submerged
        ? filterKeyShadowWidened(frame, shadowAtlas, shadowSamp, selUv, selZ - bias, sel,
            underwaterKernelRadius(frame, underwater, sel), pixel)
        : pcfCascade(shadowAtlas, shadowSamp, sel, count, selUv, selZ - bias, texelStep);
    float edge = min(min(selUv.x, 1.0 - selUv.x), min(selUv.y, 1.0 - selUv.y));

    if (sel == count - 1) {

        float border = frame.ShadowParams2.z;
        float fade = smoothstep(0.0, border, edge);

        if (underwater.submerged)
            return lerp(1.0, lerp(1.0, lit, fade) * submergedLit, strength);
        return lerp(1.0, lerp(1.0, lit, strength), fade);
    }

    float blend = frame.ShadowParams2.w;
    if (blend > 0.0 && edge < blend) {
        float2 uv2; float z2;
        if (projectCascade(frame, sel + 1, shadowPos, Ngeo, slopeSin, margin, uv2, z2)) {
            float lit2 = underwater.submerged
                ? filterKeyShadowWidened(frame, shadowAtlas, shadowSamp, uv2, z2 - bias, sel + 1,
                    underwaterKernelRadius(frame, underwater, sel + 1), pixel)
                : pcfCascade(shadowAtlas, shadowSamp, sel + 1, count, uv2, z2 - bias, texelStep);
            lit = lerp(lit2, lit, smoothstep(0.0, blend, edge));
        }
    }

    return lerp(1.0, lit * submergedLit, strength);
}

float atmosphereFogTapDistance(float distanceWorld, float onsetWorld, float greyTransmission, float u)
{
    if (distanceWorld == 0.0 || greyTransmission <= 0.0) return 0.0;
    float fraction = greyTransmission >= 1.0 - 1e-6 ? u
        : -log(1.0 - u * (1.0 - greyTransmission)) / -log(greyTransmission);
    float opticalDistance = atmosphereOnsetDistance(distanceWorld, onsetWorld) * fraction;
    return onsetWorld == 0.0 ? opticalDistance
        : min(distanceWorld, (opticalDistance + sqrt(opticalDistance * opticalDistance
            + 4.0 * opticalDistance * onsetWorld)) / 2.0);
}

float atmosphereFogKeyVisibility(LitFrame frame, AtmosphereParameters atmo, float3 fragmentRelative, float3 transmission, Texture2D<float4> shadowAtlas, SamplerState shadowSamp)
{
    int taps = int(atmo.FogShadow.z + 0.5);
    if (taps == 0 || frame.ShadowParams.y <= 0.0 || atmo.FogShadow.x + atmo.FogShadow.y == 0.0) return 1.0;
    float distanceWorld;
    float3 view = atmosphereSegmentView(atmo, fragmentRelative, distanceWorld);
    float grey = (transmission.r + transmission.g + transmission.b) / 3.0;
    int count = int(frame.ShadowParams.x + 0.5), previous = 0;
    float margin = frame.ShadowParams2.x * 2.0, sum = 0.0;
    for (int i = 0; i < 16; i++) {
        if (i >= taps) break;
        float s = atmosphereFogTapDistance(distanceWorld, atmo.FogSource.w, grey, (float(i) + 0.5) / float(taps));
        float3 point = atmo.Camera.xyz + view * s;
        float lit = 1.0;
        for (int j = 0; j < 4; j++) {
            int c = previous + j;
            if (c >= count) break;
            float2 uv; float z;
            if (!projectCascade(frame, c, point, float3(0.0), 0.0, margin, uv, z)) continue;
            previous = c;
            float atlasScale = 1.0 / float(count);
            float2 atlasUv = float2(uv.x * atlasScale + float(c) * atlasScale, uv.y);
            float storedDepth = shadowAtlas.SampleLevel(shadowSamp, atlasUv, 0.0).r;
            lit = z - (frame.ShadowParams.z + frame.ShadowParams.w) <= storedDepth ? 1.0 : 0.0;
            if (lit < 1.0 && c == count - 1) {
                float edge = min(min(uv.x, 1.0 - uv.x), min(uv.y, 1.0 - uv.y));
                float border = frame.ShadowParams2.z;
                float fade = smoothstep(0.0, border, edge);
                lit = 1.0 - fade;
            }
            break;
        }
        sum += lit;
    }
    float visibility = sum / float(taps);
    return visibility < 1.0 ? lerp(1.0, visibility, frame.ShadowParams.y) : 1.0;
}

public float3 atmosphereFogKeyShadowed(LitFrame frame, AtmosphereParameters atmo,
    Texture2D<float4> skyView, SamplerState skySampler, Texture2D<float4> shadowAtlas, SamplerState shadowSamp,
    float3 colour, float3 fragmentRelative, bool enabled, out float3 transmission) {
    transmission = float3(1.0);
    if (!enabled) return colour;
    transmission = atmosphereTransmittance(atmo, fragmentRelative);
    if (all(transmission == float3(1.0))) return colour;
    float visibility = atmosphereFogKeyVisibility(frame, atmo, fragmentRelative, transmission, shadowAtlas, shadowSamp);
    float3 haze = atmosphereFogColour(atmo, skyView, skySampler, fragmentRelative, visibility);
    return colour * transmission + haze * (float3(1.0) - transmission);
}
