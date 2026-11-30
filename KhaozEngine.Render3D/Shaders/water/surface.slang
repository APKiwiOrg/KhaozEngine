import khaoz.atmosphere;
import khaoz.watercolumn;
import khaoz.waterfft;
import khaoz.wateroptics;
import khaoz.waterparameters;
import khaoz.watershore;
import khaoz.waterwaves;

[[vk::binding(0, 0)]] Texture2D<float4> BathyTex;
[[vk::binding(1, 0)]] SamplerState BathySamp;
[[vk::binding(2, 0)]] Texture2DArray<float4> OceanMap;
[[vk::binding(3, 0)]] SamplerState OceanSamp;
// Texel loads keep the depth, optics and copied-colour reads exact. The sampler slots preserve the surface ABI.
[[vk::binding(4, 0)]] Texture2D<float4> DepthTex;
[[vk::binding(5, 0)]] SamplerState Samp;
[[vk::binding(6, 0)]] ConstantBuffer<WaterParameters> Water;
[[vk::binding(7, 0)]] ConstantBuffer<AtmosphereParameters> Atmosphere;
[[vk::binding(8, 0)]] Texture2D<float4> AtmoSkyView;
[[vk::binding(9, 0)]] SamplerState AtmoSkySampler;
[[vk::binding(10, 0)]] Texture2D<float4> OpticsTex;
[[vk::binding(11, 0)]] SamplerState OpticsSamp;
[[vk::binding(12, 0)]] Texture2D<float4> ColumnShadowAtlas;
[[vk::binding(13, 0)]] SamplerState ColumnShadowSampler;
[[vk::binding(14, 0)]] ConstantBuffer<WaterColumnFrame> WaterLitFrame;
[[vk::binding(15, 0)]] Texture2D<float4> ColumnSceneColor;
[[vk::binding(16, 0)]] SamplerState ColumnColorSampler;

struct SurfaceVertex
{
    [[vk::location(0)]] float3 position : TEXCOORD0;
};

struct ClipmapVertex
{
    [[vk::location(0)]] float3 position : TEXCOORD0;
    [[vk::location(1)]] float2 coarse : TEXCOORD1;
    [[vk::location(2)]] float cell : TEXCOORD2;
    [[vk::location(3)]] float morph : TEXCOORD3;
};

struct WaterVaryings
{
    [[vk::location(0)]] float3 vWorldPos : TEXCOORD0;
    [[vk::location(1)]] float2 vRefXz : TEXCOORD1;
    [[vk::location(2)]] float2 vFocusRot : TEXCOORD2;
    float4 position : SV_Position;
};

float3 waterVertexTap(float3 p, float bandCell, out float2 refXz, out float2 focusRot)
{
    // Keep sampling anchored in world space when the render origin changes.
    float2 worldXz = p.xz + Water.RenderOrigin.xz;
    float depth = waterBathymetry(Water, BathyTex, BathySamp, worldXz);
    float band = oceanSurfBand(Water, depth);
    if (Water.FftParams.x > 0.5)
        return p + waterFftDisplacement(Water, OceanMap, OceanSamp,
            worldXz, bandCell, depth, band, refXz, focusRot);

    refXz = worldXz;
    focusRot = float2(1.0, 0.0);
    float3 offset, normal;
    float fold;
    gerstnerEvaluate(worldXz, Water.WaveParams.w, Water.SwellParams, Water.SwellShape, offset, normal, fold);
    return p + offset;
}

[shader("vertex")]
WaterVaryings surfaceVertex(SurfaceVertex input)
{
    WaterVaryings o;
    o.vWorldPos = waterVertexTap(input.position, 0.0, o.vRefXz, o.vFocusRot);
    o.position = mul(Water.ViewProj, float4(o.vWorldPos, 1.0));
    return o;
}

[shader("vertex")]
WaterVaryings clipmapVertex(ClipmapVertex input)
{
    // Fully morphed vertices lie on the straight segment drawn by the two coarse neighbours.
    float3 weights = dot(input.coarse, input.coarse) > 0.0
        ? float3(1.0 - input.morph, 0.5 * input.morph, 0.5 * input.morph)
        : float3(1.0, 0.0, 0.0);
    WaterVaryings o;
    o.vWorldPos = float3(0.0);
    o.vRefXz = float2(0.0);
    o.vFocusRot = float2(0.0);
    for (int tap = 0; tap < 3; tap++)

  {
        float weight = tap == 0 ? weights.x : (tap == 1 ? weights.y : weights.z);
        if (weight <= 0.0) continue;
        float2 xz = input.position.xz + (tap == 0 ? float2(0.0) : (tap == 1 ? -input.coarse : input.coarse));
        float2 refXz, focusRot;
        float3 p = waterVertexTap(float3(xz.x, input.position.y, xz.y), input.cell, refXz, focusRot);
        o.vWorldPos += p * weight;
        o.vRefXz += refXz * weight;
        o.vFocusRot += focusRot * weight;
    }
    // Matrix-by-vector evaluation on Metal keeps the rasterized edges aligned with the legacy triangle route.
    o.position = mul(float4(o.vWorldPos, 1.0), transpose(Water.ViewProj));
    return o;
}

static const float KE_WHITECAP_SOFTNESS = 0.18;
static const float KE_FOLD_FLOOR = 0.73;
static const float KE_FOLD_SAMPLES = 80.0;
static const float KE_FFT_BREAKUP_SPAN = 0.5;

float3 skyAlongDirection(float3 dir, float sunStrength)

{
    if (Water.SkyParams.y > 0.5)
    {
        float3 direction = normalize(dir);
        float3 physical = atmosphereSkyValue(Atmosphere, AtmoSkyView, AtmoSkySampler, direction);
        float reflectedStrength = clamp(sunStrength, 0.0, 1.0);
        for (int i = 0; i < 8; i++)
        {
            if (i >= int(Water.SkyParams.x)) break;
            if (Water.SkyDiscHalo[i].z > 0.5)
            {
                physical += atmosphereSunDisc(Atmosphere, direction) * reflectedStrength;
            }
            else
            {
                float3 body = normalize(Water.SkyDiscDir[i].xyz);
                float angle = atan2(length(cross(direction, body)), clamp(dot(direction, body), -1.0, 1.0));
                float radius = Water.SkyDiscDir[i].w, feather = max(fwidth(angle), 1e-6);
                float edge = 1.0 - smoothstep(radius - feather * 0.5, radius + feather * 0.5, angle);
                float3 p = float3(0.0, Atmosphere.Planet.x + max(Atmosphere.Camera.w, 0.0), 0.0);
                if (!atmospherePlanetOccludes(Atmosphere, p, direction))
                    physical += Water.SkyDiscColor[i].rgb * (edge * clamp(sunStrength * Water.SkyDiscColor[i].a, 0.0, 1.0));
            }
        }
        return physical;
    }
    float up = clamp(dir.y, 0.0, 1.0);
    float t = smoothstep(0.0, 1.0, up);
    float3 col = lerp(Water.SkyHorizon.rgb, Water.SkyZenith.rgb, t);

    int discCount = int(Water.SkyParams.x);
    for (int i = 0; i < 8; i++)
    {
        if (i >= discCount) break;
        float strength = clamp(sunStrength * Water.SkyDiscColor[i].a, 0.0, 1.0);
        if (strength <= 0.0) continue;
        float sunRadius = Water.SkyDiscDir[i].w, haloStrength = Water.SkyDiscHalo[i].x, haloFalloff = Water.SkyDiscHalo[i].y;
        float d = length(dir - Water.SkyDiscDir[i].xyz);
        float feather = max(haloFalloff * 0.25, 1e-4);
        float disc = 1.0 - smoothstep(sunRadius, sunRadius + feather, d);
        float halo = 0.0;
        if (haloStrength > 0.0 && haloFalloff > 0.0)
        {
            float beyond = max(0.0, d - sunRadius);
            halo = haloStrength * exp(-beyond / haloFalloff);
        }
        float sun = clamp((disc + halo) * strength, 0.0, 1.0);
        col = lerp(col, Water.SkyDiscColor[i].rgb, sun);
    }

    if (Water.SkyGround.a >= 0.0)

    {
        col = lerp(col, Water.SkyGround.rgb, smoothstep(0.0, max(Water.SkyGround.a, 1e-5), -dir.y));
    }
    return col;
}

float surfFoamAt(float2 worldXz, float worldY, float bathyDepth, float surfBand, float2 oceanSlope)
{
    if (Water.SurfParams.x <= 0.0 || surfBand <= 0.0) return 0.0;
    float e = max(Water.SurfShape.w, 1e-3);
    float2 uvx = oceanBathyUv(Water, worldXz + float2(e, 0.0));
    float2 uvz = oceanBathyUv(Water, worldXz + float2(0.0, e));
    float dX = waterBathymetryDepth(BathyTex, BathySamp, uvx) - bathyDepth;
    float dZ = waterBathymetryDepth(BathyTex, BathySamp, uvz) - bathyDepth;
    float2 upBeach = float2(-dX, -dZ);
    float ul = length(upBeach);
    float2 onshore = ul > 1e-6 ? upBeach / ul : float2(0.0);
    float riseN = oceanRiseN(Water, worldY - Water.SurfShape.z, oceanShoal(Water, bathyDepth, surfBand, 0));
    float back = clamp(dot(oceanSlope, onshore) * KE_SURF_BACK_GAIN, 0.0, 1.0);
    return clamp(oceanSurfFoam(surfBand, oceanSurge(Water, riseN, back)) * Water.SurfParams.x, 0.0, 1.0);
}

float glintRoughnessAt(float nearR, float farR, float camDist, float fadeDistance, float footprint, float rippleLambda)

{
    float wide = max(farR, nearR);
    float distanceT = fadeDistance <= 0.0 ? 0.0 : smoothstep(0.0, fadeDistance, camDist);
    float aliasT = 0.0;
    if (footprint > 0.0 && rippleLambda > 1e-6) aliasT = clamp(footprint / (rippleLambda * 0.5), 0.0, 1.0);
    float t = max(distanceT, aliasT);
    return nearR + (wide - nearR) * t;
}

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

float2 waterNdc(float2 pixel, float2 size)
{
    return float2(pixel.x / size.x * 2.0 - 1.0, 1.0 - pixel.y / size.y * 2.0);
}

[shader("fragment")]
float4 surfaceFragment(WaterVaryings input) : SV_Target0
{
    float3 vWorldPos = input.vWorldPos;
    float2 vRefXz = input.vRefXz, vFocusRot = input.vFocusRot;
    float2 pixel = input.position.xy;
    float waveScale = Water.WaveParams.x, waveSpeed = Water.WaveParams.y, normalStrength = Water.WaveParams.z, time = Water.WaveParams.w;
    float warpStrength = Water.DetailParams.x, detailFadeDist = Water.DetailParams.y;
    float distantDetail = Water.DetailParams.z;

    // Evaluate derivatives before the per-fragment optics and depth branches.
    float footprint = max(fwidth(vWorldPos.x), fwidth(vWorldPos.z));

    // The still-plane footprint stays continuous across displaced triangle edges.
    float eyeHeight = Water.CameraPos.y - Water.SurfShape.z;
    float toStill = eyeHeight > 1e-4 ? eyeHeight / max(Water.CameraPos.y - vWorldPos.y, eyeHeight * 1e-3) : 1.0;
    float2 onStill = Water.CameraPos.xz + (vWorldPos.xz - Water.CameraPos.xz) * toStill;
    float stillFootprint = max(fwidth(onStill.x), fwidth(onStill.y));

    float2 wpAbsXz = vWorldPos.xz + Water.RenderOrigin.xz;

    float bathyDepth = waterBathymetry(Water, BathyTex, BathySamp, wpAbsXz);
    float surfBand = oceanSurfBand(Water, bathyDepth);

    float3 toEye = Water.CameraPos.xyz - vWorldPos;
    float camDist = length(toEye);
    float3 V = camDist > 1e-8 ? toEye / camDist : float3(0.0, 1.0, 0.0);
    float detail = detailScaleFor(camDist, detailFadeDist, distantDetail);

    float footprintSamples = Water.FootprintParams.x, varianceGain = max(Water.FootprintParams.y, 0.0);

    float2 oceanSlope = float2(0.0);
    float oceanFoam = 0.0;
    float oceanLost = 0.0;
    if (Water.FftParams.x > 0.5)
    {
        waterFftShading(Water, OceanMap, OceanSamp, vRefXz, vFocusRot, footprint, footprintSamples,
            bathyDepth, surfBand, oceanSlope, oceanFoam, oceanLost);
    }

    // The pixel centre and inverse raw projection are in the same frame on each backend.
    uint width, height;
    DepthTex.GetDimensions(width, height);
    float groundDepth = DepthTex.Load(int3(int2(pixel), 0)).r;
    float2 ndc = waterNdc(pixel, float2(width, height));
    float4 wp = mul(Water.InvViewProj, float4(ndc, groundDepth, 1.0));
    float3 groundWorld;
    if (Water.ColumnExtinction.w > 0.5) groundWorld = waterColumnGround(Water.InvViewProj, ndc, groundDepth, vWorldPos);
    else groundWorld = wp.xyz / wp.w;
    float depthBelowSurface = vWorldPos.y - groundWorld.y;
    float bedDepth = opticalBedDepth(Water, OpticsTex, vWorldPos, depthBelowSurface);
    float columnDepth = bedDepth;
    if (Water.ColumnExtinction.w > 0.5)
    {
        V = -waterColumnIncident(Water.InvViewProj, ndc);
        columnDepth = waterColumnDepth(Water, groundDepth, bedDepth);
    }

    float3 N;
    float lostSlopeVariance;
    float crestFold = 0.0;
    if (Water.FftParams.x > 0.5)
    {
        N = slopeToNormal(oceanSlope.x, oceanSlope.y, 1.0);
        lostSlopeVariance = oceanLost;
    }
    else
    {
        float3 nSwell, swellOffset;
        float swellFold;
        gerstnerEvaluate(vRefXz, time, Water.SwellParams, Water.SwellShape, swellOffset, nSwell, swellFold);

        float3 slope = waterSlope(wpAbsXz, time, waveScale, waveSpeed, warpStrength, detail,
                                footprint, footprintSamples, Water.RippleSpectrum);
        float3 ripple = slopeToNormal(slope.x, slope.y, normalStrength);

        float swellAtten = 1.0;
        float swellLostVar = 0.0;
        float foldAtten = 1.0;
        float swAmp = Water.SwellParams.x, swLambda = Water.SwellParams.y;
        if (swAmp > 0.0 && swLambda > 0.0)
        {
            int sn = clamp(int(Water.SwellShape.z + 0.5), 1, KE_MAX_SWELL);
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
        N = nLen > 1e-8 ? nSum / nLen : float3(0.0, 1.0, 0.0);

        lostSlopeVariance = slope.z * normalStrength * normalStrength + swellLostVar;
    }

    float3 body = float3(0.0);
    float bodyAlpha = 0.0;
    if (Water.ColumnExtinction.w <= 0.5)
    {
        float shallowDepth = Water.DetailParams.w;
        float3 absorb = Water.Absorption.rgb;
        if (absorb.r + absorb.g + absorb.b > 0.0)
        {
            float3 tr = exp(-absorb * max(bedDepth, 0.0));
            body = Water.DeepColor.rgb + (Water.ShallowColor.rgb - Water.DeepColor.rgb) * tr;
            bodyAlpha = lerp(Water.DeepColor.a, Water.ShallowColor.a, (tr.r + tr.g + tr.b) * (1.0 / 3.0));
        }
        else
        {
            float shallowW = shallowDepth <= 0.0 ? 0.0
                : 1.0 - smoothstep(0.0, 1.0, clamp(bedDepth / shallowDepth, 0.0, 1.0));
            body = lerp(Water.DeepColor.rgb, Water.ShallowColor.rgb, shallowW);
            bodyAlpha = lerp(Water.DeepColor.a, Water.ShallowColor.a, shallowW);
        }
    }

    float3 Lsun = -normalize(Water.LightDir.xyz);

    float skyReflStrength = Water.ReflectGlint.x, skyReflSun = Water.ReflectGlint.y;
    float3 reflectColor = Water.HorizonColor.rgb;
    if (skyReflStrength > 0.0)
    {
        float3 R = reflect(-V, N);
        reflectColor = lerp(Water.HorizonColor.rgb, skyAlongDirection(R, skyReflSun), clamp(skyReflStrength, 0.0, 1.0));
    }

    float ndotv = clamp(dot(N, V), 0.0, 1.0);

    float fx = clamp(1.0 - ndotv, 0.0, 1.0);
    float fresnel = fx * fx * fx * fx * fx;
    float3 tint = float3(0.0);
    float tintAlpha = 0.0;
    if (Water.ColumnExtinction.w <= 0.5)
    {
        tint = lerp(body, reflectColor, fresnel);
        tintAlpha = lerp(bodyAlpha, Water.HorizonColor.a, fresnel);
    }

    float glintStrength = Water.ShoreGlint.y, glintExponent = Water.ShoreGlint.z;
    float glintRough = Water.ReflectGlint.z, glintDistantRough = Water.ReflectGlint.w;
    float glint = 0.0;
    if (glintStrength > 0.0)
    {
        float3 H = V + Lsun;
        float hLen = length(H);
        if (hLen > 1e-8)
        {
            H /= hLen;
            float ndoth = max(dot(N, H), 0.0);
            if (glintRough > 0.0)
            {
                float rough = glintRoughnessAt(glintRough, glintDistantRough, camDist, detailFadeDist,
                                               footprint, max(waveScale, 1e-4) * KE_TWO_PI);

                float wideA = max(rough, 1e-3);
                wideA *= wideA;
                float nearA = max(glintRough, 1e-3);
                nearA *= nearA;
                float a = min(max(wideA, sqrt(nearA * nearA + 2.0 * max(lostSlopeVariance, 0.0) * varianceGain)), 1.0);
                float a2 = a * a;
                float denom = ndoth * ndoth * (a2 - 1.0) + 1.0;
                float lobe = a2 / max(denom, 1e-6);
                lobe *= lobe;
                float ndotl = max(dot(N, Lsun), 0.0);
                float k = a * 0.5;
                float gv = ndotv / (ndotv * (1.0 - k) + k);
                float gl = ndotl / (ndotl * (1.0 - k) + k);
                glint = lobe * gv * gl * ndotl * glintStrength;
            }
            else
            {
                glint = pow(ndoth, max(glintExponent, 1.0)) * glintStrength;
            }
        }
    }

    float foamStrength = Water.FoamParams.x;
    float foam = 0.0;
    if (foamStrength > 0.0 || (Water.BathyParams.x > 0.5 && Water.SurfParams.x > 0.0))
    {
        float threshold = 1.0 - clamp(Water.FoamParams.y, 0.0, 1.0);

        float crest = Water.FftParams.x > 0.5
            ? oceanFoam
            : smoothstep(threshold, threshold + KE_WHITECAP_SOFTNESS, crestFold);
        float shoreWidth = Water.FoamParams.z;
        float band = shoreWidth <= 0.0 ? 0.0
            : 1.0 - smoothstep(0.0, 1.0, clamp(bedDepth / shoreWidth, 0.0, 1.0));

        float mask = Water.FftParams.x > 0.5
            ? fftFoamBreakup(oceanFoam)
            : foamPattern(wpAbsXz, time * waveSpeed, Water.FoamParams.w);
        float surf = surfFoamAt(wpAbsXz, vWorldPos.y, bathyDepth, surfBand, oceanSlope);

        foam = clamp(max(max(crest, band) * mask * foamStrength, surf), 0.0, 1.0);
    }

    float shoreFadeDist = Water.ShoreGlint.x;
    float shoreFade = shoreFadeDist <= 0.0 ? 1.0 : smoothstep(0.0, 1.0, clamp(bedDepth / shoreFadeDist, 0.0, 1.0));

    if (Water.ColumnExtinction.w > 0.5)

    {
        float3 bed = ColumnSceneColor.Load(int3(int2(pixel), 0)).rgb;
        ColumnSceneColor.GetDimensions(width, height);
        float3 incident = waterColumnIncident(Water.InvViewProj, waterNdc(pixel, float2(width, height)));
        return float4(waterColumnComposite(Water, WaterLitFrame, Atmosphere, AtmoSkyView, AtmoSkySampler,
            ColumnShadowAtlas, ColumnShadowSampler, bed, pixel, incident, vWorldPos, N, columnDepth,
            reflectColor, fresnel, glint, foam, shoreFade), 1.0);
    }

    float opacity = Water.ShoreGlint.w;
    float3 rgb = tint + Water.LightColor.rgb * glint;
    float alpha = tintAlpha * opacity * shoreFade;

    rgb = lerp(rgb, Water.FoamColor.rgb, foam);
    alpha = lerp(alpha, max(alpha, Water.FoamColor.a * opacity * shoreFade), foam);
    if (alpha <= 0.001) discard;
    float3 transmission;
    rgb = shadeAtmosphereFog(Atmosphere, AtmoSkyView, AtmoSkySampler, rgb, vWorldPos, false, Water.SkyParams.y > 0.5, transmission);
    return float4(rgb, alpha);
}
