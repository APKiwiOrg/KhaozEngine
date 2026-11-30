module "khaoz.watercolumn";

import khaoz.atmosphere;
import khaoz.shadowvisibility;
import khaoz.waterparameters;
import khaoz.waterrefraction;

public struct WaterColumnFrame
{
    // The model shadow prefix also fits in the standalone water renderer's 1024-byte allocation.
    public float4 LitPrefix[43];
    public float4x4 ColumnShadowMat[4];
    public float4 ColumnShadowParams;
    public float4 ColumnShadowParams2;
    public float4 ColumnShadowNormalOffsets;
};

bool waterColumnProject(WaterColumnFrame frame, int i, float3 position, float3 normal,
    float slopeSin, float margin, out float2 uv, out float depth)
{
    float3 samplePos = position + normal * (frame.ColumnShadowNormalOffsets[i] * slopeSin);
    float4 clip = mul(frame.ColumnShadowMat[i], float4(samplePos, 1.0));
    uv = float2(0.0);
    depth = 0.0;
    if (clip.w <= 0.0) return false;
    float3 projected = clip.xyz / clip.w;
    uv = projected.xy * 0.5 + 0.5;
    uv.y = 1.0 - uv.y;
    depth = projected.z;
    return !(uv.x < margin || uv.x > 1.0 - margin || uv.y < margin || uv.y > 1.0 - margin || depth < 0.0 || depth > 1.0);
}

float waterColumnCompare(Texture2D<float4> atlas, SamplerState shadowSampler, int cascade, int count, float2 uv, float depth, float texelStep, bool surface)

{
    if (surface)
        return pcfCascade(atlas, shadowSampler, cascade, count, uv, depth, texelStep);
    // A refracted stratum uses one point comparison at its light-entry position.
    float2 atlasUv = float2((uv.x + float(cascade)) / float(count), uv.y);
    float stored = atlas.SampleLevel(shadowSampler, atlasUv, 0.0).r;
    return depth <= stored ? 1.0 : 0.0;
}

float waterColumnVisibility(WaterColumnFrame frame, Texture2D<float4> atlas, SamplerState shadowSampler,
    float3 lightDirection, float3 position, float3 normal, bool surface)
{
    float strength = frame.ColumnShadowParams.y;
    if (strength <= 0.0) return 1.0;
    int count = int(frame.ColumnShadowParams.x + 0.5);
    float texelStep = frame.ColumnShadowParams2.x;
    float ndl = max(dot(normal, -normalize(lightDirection)), 0.0);
    float slopeSin = sqrt(max(0.0, 1.0 - ndl * ndl));
    float slope = clamp(1.0 - ndl, 0.0, 1.0);
    float bias = frame.ColumnShadowParams.z + frame.ColumnShadowParams.w * slope;
    float margin = texelStep * 2.0;
    int sel = -1; float2 selUv = float2(0.0); float selZ = 0.0;
    for (int i = 0; i < 4; i++)
    {
        if (i >= count) break;
        float2 uv; float z;
        if (!waterColumnProject(frame, i, position, normal, slopeSin, margin, uv, z)) continue;
        sel = i; selUv = uv; selZ = z; break;
    }
    if (sel < 0) return 1.0;
    float lit = waterColumnCompare(atlas, shadowSampler, sel, count, selUv, selZ - bias, texelStep, surface);
    float edge = min(min(selUv.x, 1.0 - selUv.x), min(selUv.y, 1.0 - selUv.y));
    if (sel == count - 1)
    {
        float fade = smoothstep(0.0, frame.ColumnShadowParams2.z, edge);
        return lerp(1.0, lerp(1.0, lit, strength), fade);
    }
    float blend = frame.ColumnShadowParams2.w;
    if (blend > 0.0 && edge < blend)
    {
        float2 uv2; float z2;
        if (waterColumnProject(frame, sel + 1, position, normal, slopeSin, margin, uv2, z2))
        {
            float lit2 = waterColumnCompare(atlas, shadowSampler, sel + 1, count, uv2, z2 - bias, texelStep, surface);
            lit = lerp(lit2, lit, smoothstep(0.0, blend, edge));
        }
    }
    return lerp(1.0, lit, strength);
}

float waterColumnQ(float k, float d)

{
    float x = k * d;
    if (abs(x) < 0.0001) return d * (1.0 - x * 0.5 + x * x / 6.0);
    return (1.0 - exp(-x)) / k;
}

float waterColumnInvertQ(float k, float mass)

{
    float x = k * mass;
    if (abs(x) < 0.0001) return mass * (1.0 + x * 0.5 + x * x / 3.0);
    return -log(max(1.0 - x, 1e-30)) / k;
}

float waterColumnIntegral(float sigma, float mu, float mu0, float offset, float start, float end)

{
    float split = clamp(-offset / mu, start, end);
    float above = exp(-sigma * start) * waterColumnQ(sigma, split - start);
    float h = max(0.0, offset + mu * split);
    float below = exp(-sigma * (split + h / mu0)) * waterColumnQ(sigma * (1.0 + mu / mu0), end - split);
    return above + below;
}

float3 waterColumnWeights(float3 sigma, float mu, float mu0, float offset, float start, float end)

{
    return float3(waterColumnIntegral(sigma.r, mu, mu0, offset, start, end),
                waterColumnIntegral(sigma.g, mu, mu0, offset, start, end),
                waterColumnIntegral(sigma.b, mu, mu0, offset, start, end));
}

// Removing constant attenuation from the normalized CDF avoids underflow in troughs.
float waterColumnQuantile(float sigma, float mu, float mu0, float d, float offset, float quantile)
{
    if (quantile <= 0.0) return 0.0;
    if (quantile >= 1.0) return d;
    float k = sigma * (1.0 + mu / mu0);
    if (abs(k * d) < 0.0001) return quantile * d;
    float split = clamp(-offset / mu, 0.0, d);
    float above = waterColumnQ(sigma, split), belowScale = exp(-sigma * split);
    float mass = quantile * (above + belowScale * waterColumnQ(k, d - split));
    float s = mass <= above ? waterColumnInvertQ(sigma, mass)
        : split + waterColumnInvertQ(k, (mass - above) / belowScale);
    return clamp(s, 0.0, d);
}

float3 waterColumnH(float3 a, float mu)

{
    return float3(1.0 + 2.0 * mu) / (float3(1.0) + 2.0 * mu * sqrt(float3(1.0) - a));
}

float waterColumnFiniteDepthChannel(float sigma, float mu, float mu0, float d, float offset)

{
    float h0 = max(0.0, offset), hd = max(0.0, offset + mu * d);
    float x = sigma * (d + (hd - h0) / mu0);
    float finite = abs(x) < 0.0001 ? x * (1.0 - x * 0.5 + x * x / 6.0) : 1.0 - exp(-x);
    return exp(-sigma * h0 / mu0) * finite;
}

float3 waterColumnFiniteDepth(float3 sigma, float mu, float mu0, float d, float offset)

{
    return float3(waterColumnFiniteDepthChannel(sigma.r, mu, mu0, d, offset),
                waterColumnFiniteDepthChannel(sigma.g, mu, mu0, d, offset),
                waterColumnFiniteDepthChannel(sigma.b, mu, mu0, d, offset));
}

bool waterColumnUnproject(float4x4 invViewProj, float2 xy, float depth, out float3 point)

{
    point = float3(0.0);
    float4 p = mul(invViewProj, float4(xy, depth, 1.0));
    if (any(isnan(p)) || any(isinf(p)) || abs(p.w) <= 1e-8) return false;
    point = p.xyz / p.w;
    return !any(isnan(point)) && !any(isinf(point));
}

public float3 waterColumnIncident(float4x4 invViewProj, float2 xy)

{
    float3 nearPoint, farPoint;
    if (!waterColumnUnproject(invViewProj, xy, 0.0, nearPoint) || !waterColumnUnproject(invViewProj, xy, 0.5, farPoint))
        return float3(0.0, -1.0, 0.0);
    float3 delta = farPoint - nearPoint;
    float len = length(delta);
    return isnan(len) || isinf(len) || len <= 1e-8 ? float3(0.0, -1.0, 0.0) : delta / len;
}

public float3 waterColumnGround(float4x4 invViewProj, float2 xy, float depth, float3 S)

{
    float3 point;
    if (depth >= 0.0 && depth < 1.0 && waterColumnUnproject(invViewProj, xy, depth, point)) return point;

    if (waterColumnUnproject(invViewProj, xy, 0.9999, point)) return point;
    return S;
}

public float waterColumnDepth(WaterParameters water, float rawDepth, float bedDepth)

{
    float meanSigma = (water.ColumnExtinction.r + water.ColumnExtinction.g + water.ColumnExtinction.b) / 3.0;
    float limit = 8.0 * (3.0 / meanSigma);
    if (water.OpticsParams.y < 0.5 && (isnan(rawDepth) || isinf(rawDepth) || rawDepth < 0.0 || rawDepth >= 1.0))
        return min(max(bedDepth, 0.0), limit);
    return max(bedDepth, 0.0);
}

float waterColumnJitter(float2 pixel, float phase)

{
    return frac(52.9829189 * frac(dot(pixel + phase * float2(5.588238, 5.588238), float2(0.06711056, 0.00583715))));
}

public float3 waterColumnComposite(WaterParameters water, WaterColumnFrame frame,
    AtmosphereParameters atmo, Texture2D<float4> sky, SamplerState skySampler,
    Texture2D<float4> atlas, SamplerState shadowSampler, float3 copiedBed, float2 pixel, float3 incident,
    float3 S, float3 N, float bedDepth, float3 reflection, float fresnel, float glint, float foam, float shoreFade)
{
    float3 v = refract(incident, N, 1.0 / UnderwaterRefractiveIndex);
    float mu = max(-v.y, 0.0001);
    float d = max(bedDepth, 0.0) / mu;
    float3 sigma = water.ColumnExtinction.rgb, a = water.ColumnAlbedo.rgb;
    float3 T = exp(-sigma * d);
    float3 t = waterSunTravel(water.LightDir.xyz);
    float mu0 = max(-t.y, 0.0001), offset = water.SurfShape.z - S.y;
    bool sunActive = water.LightDir.y < 0.0;
    float3 sun = sunActive ? water.LightColor.rgb : float3(0.0), ambient = frame.LitPrefix[6].rgb;
    float surfaceVisibility = sunActive ? waterColumnVisibility(frame, atlas, shadowSampler, water.LightDir.xyz, S, N, true) : 0.0;
    glint *= surfaceVisibility;
    float jitter = waterColumnJitter(pixel, water.ColumnAlbedo.w);
    float meanSigma = (sigma.r + sigma.g + sigma.b) / 3.0;
    float3 sunWeights = float3(0.0);
    float start = 0.0, meanVisibility = 0.0;
    for (int i = 0; i < 4; i++)
    {
        float end = i == 3 ? d : waterColumnQuantile(meanSigma, mu, mu0, d, offset, float(i + 1) / 4.0);
        float s = waterColumnQuantile(meanSigma, mu, mu0, d, offset, (float(i) + jitter) / 4.0);
        float3 X = S + v * s;
        float depth = max(0.0, water.SurfShape.z - X.y);
        float3 E = X - t * (depth / mu0);
        E.y = max(X.y, water.SurfShape.z);
        float visibility = sunActive ? waterColumnVisibility(frame, atlas, shadowSampler, water.LightDir.xyz, E, float3(0.0, 1.0, 0.0), false) : 1.0;
        sunWeights += waterColumnWeights(sigma, mu, mu0, offset, start, end) * visibility;
        meanVisibility += visibility * 0.25;
        start = end;
    }

    // One quarter is the isotropic phase in the engine light units.
    float3 singleSun = sun * water.ColumnScattering.rgb * 0.25 * sunWeights;
    float3 singleAmbient = ambient * water.ColumnScattering.rgb * 0.25 * waterColumnWeights(sigma, mu, 1.0, offset, 0.0, d);
    float3 h = waterColumnH(a, mu);
    float3 multiSun = sun * a * mu0 / (4.0 * (mu + mu0)) * (h * waterColumnH(a, mu0) - float3(1.0))
        * waterColumnFiniteDepth(sigma, mu, mu0, d, offset);
    float3 multiSky = ambient * a / (4.0 * (mu + 1.0)) * (h * waterColumnH(a, 1.0) - float3(1.0))
        * waterColumnFiniteDepth(sigma, mu, 1.0, d, offset);
    float3 scatter = singleSun + singleAmbient + (multiSun + multiSky) * meanVisibility;
    float q = foam * clamp(water.FoamColor.a, 0.0, 1.0);
    float3 foamLight = ambient + sun * max(dot(N, -normalize(water.LightDir.xyz)), 0.0) * surfaceVisibility;
    float3 own = (1.0 - q) * ((1.0 - fresnel) * scatter + fresnel * reflection + sun * glint)
        + q * water.FoamColor.rgb * foamLight;
    float3 W = (1.0 - q) * (1.0 - fresnel) * T;
    float3 fogT = float3(1.0), fogColor = float3(0.0);
    if (water.SkyParams.y > 0.5)
    {
        fogT = atmosphereTransmittance(atmo, S);
        fogColor = atmosphereFogColour(atmo, sky, skySampler, S);
    }
    float3 inside = copiedBed * W + own * fogT + fogColor * (float3(1.0) - fogT) * (float3(1.0) - W);
    return lerp(copiedBed, inside, shoreFade);
}
