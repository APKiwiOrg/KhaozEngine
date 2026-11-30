module "khaoz.watersurfacelight";

import khaoz.waterparameters;
import khaoz.waterwaves;

float glintRoughnessAt(float nearR, float farR, float camDist, float fadeDistance, float footprint, float rippleLambda)
{
    float wide = max(farR, nearR);
    float distanceT = fadeDistance <= 0.0 ? 0.0 : smoothstep(0.0, fadeDistance, camDist);
    float aliasT = 0.0;
    if (footprint > 0.0 && rippleLambda > 1e-6) aliasT = clamp(footprint / (rippleLambda * 0.5), 0.0, 1.0);
    float t = max(distanceT, aliasT);
    return nearR + (wide - nearR) * t;
}

public float waterSurfaceGlint(WaterParameters water, float3 N, float3 V, float3 Lsun,
    float ndotv, float camDist, float footprint, float lostSlopeVariance)
{
    float glintStrength = water.ShoreGlint.y, glintExponent = water.ShoreGlint.z;
    float glintRough = water.ReflectGlint.z, glintDistantRough = water.ReflectGlint.w;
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
                float rough = glintRoughnessAt(glintRough, glintDistantRough, camDist, water.DetailParams.y,
                                               footprint, max(water.WaveParams.x, 1e-4) * KE_TWO_PI);

                float wideA = max(rough, 1e-3);
                wideA *= wideA;
                float nearA = max(glintRough, 1e-3);
                nearA *= nearA;
                float varianceGain = max(water.FootprintParams.y, 0.0);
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
    return glint;
}

float4 waterSurfaceTint(WaterParameters water, float bedDepth, float3 reflection, float fresnel)
{
    float3 body;
    float bodyAlpha;
    float shallowDepth = water.DetailParams.w;
    float3 absorb = water.Absorption.rgb;
    if (absorb.r + absorb.g + absorb.b > 0.0)
    {
        float3 tr = exp(-absorb * max(bedDepth, 0.0));
        body = water.DeepColor.rgb + (water.ShallowColor.rgb - water.DeepColor.rgb) * tr;
        bodyAlpha = lerp(water.DeepColor.a, water.ShallowColor.a, (tr.r + tr.g + tr.b) * (1.0 / 3.0));
    }
    else
    {
        float shallowW = shallowDepth <= 0.0 ? 0.0
            : 1.0 - smoothstep(0.0, 1.0, clamp(bedDepth / shallowDepth, 0.0, 1.0));
        body = lerp(water.DeepColor.rgb, water.ShallowColor.rgb, shallowW);
        bodyAlpha = lerp(water.DeepColor.a, water.ShallowColor.a, shallowW);
    }
    return float4(lerp(body, reflection, fresnel), lerp(bodyAlpha, water.HorizonColor.a, fresnel));
}

public float4 waterSurfaceComposite(WaterParameters water, float bedDepth, float3 reflection,
    float fresnel, float glint, float foam, float shoreFade)
{
    float4 tint = waterSurfaceTint(water, bedDepth, reflection, fresnel);
    float opacity = water.ShoreGlint.w;
    float3 rgb = tint.rgb + water.LightColor.rgb * glint;
    float alpha = tint.a * opacity * shoreFade;

    rgb = lerp(rgb, water.FoamColor.rgb, foam);
    alpha = lerp(alpha, max(alpha, water.FoamColor.a * opacity * shoreFade), foam);
    return float4(rgb, alpha);
}
