import khaoz.atmosphere;
import khaoz.fullscreen;

struct SkyParameters
{
    float4 Horizon;
    float4 Zenith;
    float4 Res;
    float4 Ground;
    float4 HorizonRay;
    float4 HorizonUp;
    float4 DiscColor[8];
    float4 DiscPlace[8];
    float4 DiscHalo[8];
    float4 DiscDirection[8];
};

[[vk::binding(0, 0)]] ConstantBuffer<SkyParameters> Sky;
[[vk::binding(1, 0)]] ConstantBuffer<AtmosphereParameters> Atmosphere;
[[vk::binding(2, 0)]] Texture2D<float4> AtmoSkyView;
[[vk::binding(3, 0)]] SamplerState AtmoSkySampler;

[shader("vertex")]
float4 vertexMain(uint vertexId : SV_VertexID) : SV_Position
{
    return float4(fullscreenTriangle(vertexId).position.xy, 1.0, 1.0);
}

float3 physicalSky(float2 ndc, int discCount)
{
    float2 v = ndc * Atmosphere.Ray.xy + Atmosphere.Ray.zw;
    float3 direction = Atmosphere.Res.z > 0.5 ? -normalize(Atmosphere.Back.xyz)
        : normalize(v.x * Atmosphere.Right.xyz + v.y * Atmosphere.Up.xyz - Atmosphere.Back.xyz);
    float3 color = atmosphereSkyValue(Atmosphere, AtmoSkyView, AtmoSkySampler, direction);
    for (int i = 0; i < 8; i++)
    {
        if (i < discCount)
        {
            if (Sky.DiscHalo[i].y > 0.5)
            {
                color += atmosphereSunDisc(Atmosphere, direction);
            }
            else
            {
                float3 body = normalize(Sky.DiscDirection[i].xyz);
                float angle = atan2(length(cross(direction, body)), clamp(dot(direction, body), -1.0, 1.0));
                float feather = max(fwidth(angle), 1e-6);
                float radius = Sky.DiscDirection[i].w;
                float edge = 1.0 - smoothstep(radius - feather * 0.5, radius + feather * 0.5, angle);
                float3 p = float3(0.0, Atmosphere.Planet.x + max(Atmosphere.Camera.w, 0.0), 0.0);
                if (!atmospherePlanetOccludes(Atmosphere, p, direction))
                    color += Sky.DiscColor[i].rgb * (edge * saturate(Sky.DiscColor[i].a));
            }
        }
    }
    return color;
}

float3 proceduralSky(float2 ndc, int discCount)
{
    float sinElevation = 0.0;
    float up = saturate(ndc.y * 0.5 + 0.5);
    if (Sky.HorizonUp.w > 0.5)
    {
        float2 v = ndc * Sky.HorizonRay.xy + Sky.HorizonRay.zw;
        sinElevation = (v.x * Sky.HorizonUp.x + v.y * Sky.HorizonUp.y - Sky.HorizonUp.z) / sqrt(dot(v, v) + 1.0);
        up = saturate(sinElevation);
    }
    float3 color = lerp(Sky.Horizon.rgb, Sky.Zenith.rgb, smoothstep(0.0, 1.0, up));
    for (int i = 0; i < 8 && i < discCount; i++)
    {
        float radius = Sky.DiscPlace[i].z;
        float haloStrength = Sky.DiscPlace[i].w;
        float haloFalloff = Sky.DiscHalo[i].x;
        float dx = (ndc.x - Sky.DiscPlace[i].x) * Sky.Res.z;
        float dy = ndc.y - Sky.DiscPlace[i].y;
        float distance = sqrt(dx * dx + dy * dy);
        float feather = max(haloFalloff * 0.25, 1e-4);
        float disc = 1.0 - smoothstep(radius, radius + feather, distance);
        float halo = 0.0;
        if (haloStrength > 0.0 && haloFalloff > 0.0)
            halo = haloStrength * exp(-max(0.0, distance - radius) / haloFalloff);
        float opacity = saturate(disc + halo) * saturate(Sky.DiscColor[i].a);
        color = lerp(color, Sky.DiscColor[i].rgb, opacity);
    }
    if (Sky.HorizonUp.w > 0.5)
        color = lerp(color, Sky.Ground.rgb, smoothstep(0.0, max(Sky.Ground.a, 1e-5), -sinElevation));
    return color;
}

[shader("fragment")]
float4 fragmentMain(float4 position : SV_Position) : SV_Target0
{
    float2 pixel = position.xy * Sky.Res.xy * 2.0;
    float2 ndc = float2(pixel.x - 1.0, 1.0 - pixel.y);
    int discCount = int(Sky.Res.w);
    // The atmosphere ring can retain enabled segments when a disabled frame skips its upload.
    if (Sky.Horizon.w > 0.5)
        return float4(physicalSky(ndc, discCount), 1.0);
    return float4(proceduralSky(ndc, discCount), 1.0);
}
