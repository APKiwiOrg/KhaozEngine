module "khaoz.watersky";

import khaoz.atmosphere;
import khaoz.waterparameters;

float3 skyAlongDirection(WaterParameters water, AtmosphereParameters atmosphere,
    Texture2D<float4> sky, SamplerState skySampler, float3 dir, float sunStrength)
{
    if (water.SkyParams.y > 0.5)
    {
        float3 direction = normalize(dir);
        float3 physical = atmosphereSkyValue(atmosphere, sky, skySampler, direction);
        float reflectedStrength = clamp(sunStrength, 0.0, 1.0);
        for (int i = 0; i < 8; i++)
        {
            if (i >= int(water.SkyParams.x)) break;
            if (water.SkyDiscHalo[i].z > 0.5)
            {
                physical += atmosphereSunDisc(atmosphere, direction) * reflectedStrength;
            }
            else
            {
                float3 body = normalize(water.SkyDiscDir[i].xyz);
                float angle = atan2(length(cross(direction, body)), clamp(dot(direction, body), -1.0, 1.0));
                float radius = water.SkyDiscDir[i].w, feather = max(fwidth(angle), 1e-6);
                float edge = 1.0 - smoothstep(radius - feather * 0.5, radius + feather * 0.5, angle);
                float3 p = float3(0.0, atmosphere.Planet.x + max(atmosphere.Camera.w, 0.0), 0.0);
                if (!atmospherePlanetOccludes(atmosphere, p, direction))
                    physical += water.SkyDiscColor[i].rgb * (edge * clamp(sunStrength * water.SkyDiscColor[i].a, 0.0, 1.0));
            }
        }
        return physical;
    }
    float up = clamp(dir.y, 0.0, 1.0);
    float t = smoothstep(0.0, 1.0, up);
    float3 col = lerp(water.SkyHorizon.rgb, water.SkyZenith.rgb, t);

    int discCount = int(water.SkyParams.x);
    for (int i = 0; i < 8; i++)
    {
        if (i >= discCount) break;
        float strength = clamp(sunStrength * water.SkyDiscColor[i].a, 0.0, 1.0);
        if (strength <= 0.0) continue;
        float sunRadius = water.SkyDiscDir[i].w, haloStrength = water.SkyDiscHalo[i].x, haloFalloff = water.SkyDiscHalo[i].y;
        float d = length(dir - water.SkyDiscDir[i].xyz);
        float feather = max(haloFalloff * 0.25, 1e-4);
        float disc = 1.0 - smoothstep(sunRadius, sunRadius + feather, d);
        float halo = 0.0;
        if (haloStrength > 0.0 && haloFalloff > 0.0)
        {
            float beyond = max(0.0, d - sunRadius);
            halo = haloStrength * exp(-beyond / haloFalloff);
        }
        float sun = clamp((disc + halo) * strength, 0.0, 1.0);
        col = lerp(col, water.SkyDiscColor[i].rgb, sun);
    }

    if (water.SkyGround.a >= 0.0)
    {
        col = lerp(col, water.SkyGround.rgb, smoothstep(0.0, max(water.SkyGround.a, 1e-5), -dir.y));
    }
    return col;
}

public float3 waterSkyReflection(WaterParameters water, AtmosphereParameters atmosphere,
    Texture2D<float4> sky, SamplerState skySampler, float3 V, float3 N)
{
    float skyReflStrength = water.ReflectGlint.x, skyReflSun = water.ReflectGlint.y;
    float3 reflectColor = water.HorizonColor.rgb;
    if (skyReflStrength > 0.0)
    {
        float3 R = reflect(-V, N);
        reflectColor = lerp(water.HorizonColor.rgb, skyAlongDirection(water, atmosphere, sky, skySampler, R, skyReflSun), clamp(skyReflStrength, 0.0, 1.0));
    }
    return reflectColor;
}
