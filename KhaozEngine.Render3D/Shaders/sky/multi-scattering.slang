import khaoz.atmosphere;
import khaoz.fullscreen;

[[vk::binding(0, 0)]] ConstantBuffer<AtmosphereParameters> Atmosphere;
[[vk::binding(1, 0)]] Texture2D<float4> AtmoTransmittance;
[[vk::binding(2, 0)]] SamplerState AtmoClampSampler;

[shader("vertex")]
float4 vertexMain(uint vertexId : SV_VertexID) : SV_Position
{
    return fullscreenTriangle(vertexId).position;
}

[shader("fragment")]
float4 fragmentMain(float4 position : SV_Position) : SV_Target0
{
    float2 parameters = atmosphereMultiParameters(Atmosphere, position.xy / float2(32.0, 32.0));
    float3 p = float3(0.0, Atmosphere.Planet.x + parameters.x, 0.0);
    float3 light = float3(sqrt(max(1.0 - parameters.y * parameters.y, 0.0)), parameters.y, 0.0);
    float3 radiance = float3(0.0), response = float3(0.0);
    for (int z = 0; z < 8; z++)
    {
        for (int a = 0; a < 8; a++)
        {
            float3 integratedResponse;
            radiance += atmosphereIntegrateSingleScattering(Atmosphere, AtmoTransmittance, AtmoClampSampler,
                p, atmosphereEqualSolidAngleDirection(z, a), light, integratedResponse);
            response += integratedResponse;
        }
    }
    return float4(atmosphereMultiScatteringSeries(radiance / 64.0, response / 64.0), 1.0);
}
