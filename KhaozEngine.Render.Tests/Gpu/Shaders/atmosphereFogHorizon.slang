import khaoz.atmosphere;
import khaoz.fullscreen;

[[vk::binding(0, 0)]] ConstantBuffer<AtmosphereParameters> Atmo;
[[vk::binding(1, 0)]] Texture2D<float4> SkyView;
[[vk::binding(2, 0)]] SamplerState SkySampler;

[shader("vertex")]
float4 vertexMain(uint vertexId : SV_VertexID) : SV_Position
{
    return fullscreenTriangle(vertexId).position;
}

[shader("fragment")]
float4 fragmentMain(float4 position : SV_Position) : SV_Target0
{
    float3 point = Atmo.Camera.xyz + float3(-100000.0, 0.0, 0.0);
    if (position.x < 1.0)
    {
        float step = 0.0001 * AtmospherePi / 180.0;
        float3 at = atmosphereFogColour(Atmo, SkyView, SkySampler, point);
        float3 above = atmosphereFogColour(Atmo, SkyView, SkySampler,
            Atmo.Camera.xyz + float3(-cos(step), sin(step), 0.0) * 100000.0);
        return float4((above - at) / (step * length(at)), 1.0);
    }

    AtmosphereParameters parameters = Atmo;
    bool activeFog = position.x < 2.0;
    bool vacuum = position.x >= 3.0;
    if (vacuum) parameters.Planet.w = 0.0;
    bool enabled = activeFog || vacuum;
    float3 color = float3(0.25, 0.5, 0.75);
    float3 transmission;
    float3 additive = shadeAtmosphereFog(parameters, SkyView, SkySampler, color, point,
        true, enabled, transmission);
    float3 ordinaryTransmission;
    float3 ordinary = shadeAtmosphereFog(parameters, SkyView, SkySampler, color, point,
        false, enabled, ordinaryTransmission);
    bool colorMatchesRoute = activeFog
        ? all(additive == color * transmission) && any(ordinary > additive)
        : all(additive == color) && all(ordinary == color);
    return float4(transmission, all(ordinaryTransmission == transmission) && colorMatchesRoute ? 1.0 : 0.0);
}
