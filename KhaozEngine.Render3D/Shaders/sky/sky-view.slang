import khaoz.atmosphere;
import khaoz.fullscreen;

[[vk::binding(0, 0)]] ConstantBuffer<AtmosphereParameters> Atmosphere;
[[vk::binding(1, 0)]] Texture2D<float4> AtmoTransmittance;
[[vk::binding(2, 0)]] Texture2D<float4> AtmoMultiScattering;
[[vk::binding(3, 0)]] SamplerState AtmoClampSampler;

[shader("vertex")]
float4 vertexMain(uint vertexId : SV_VertexID) : SV_Position
{
    return fullscreenTriangle(vertexId).position;
}

[shader("fragment")]
float4 fragmentMain(float4 position : SV_Position) : SV_Target0
{
    float radius = Atmosphere.Planet.x + max(Atmosphere.Camera.w, 0.0);
    float3 p = float3(0.0, radius, 0.0);
    float3 direction = atmosphereSkyDirection(Atmosphere, position.xy / float2(192.0, 108.0), radius);
    float3 radiance = atmosphereIntegrateSkyScattering(Atmosphere, AtmoTransmittance, AtmoMultiScattering,
        AtmoClampSampler, p, direction, Atmosphere.Sun.xyz);
    if (Atmosphere.Moon.w > 0.0)
        radiance += Atmosphere.Moon.w * atmosphereIntegrateSkyScattering(Atmosphere, AtmoTransmittance,
            AtmoMultiScattering, AtmoClampSampler, p, direction, Atmosphere.Moon.xyz);
    return float4(radiance, 1.0);
}
