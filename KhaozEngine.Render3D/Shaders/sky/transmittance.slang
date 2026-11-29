import khaoz.atmosphere;
import khaoz.fullscreen;

[[vk::binding(0, 0)]] ConstantBuffer<AtmosphereParameters> Atmosphere;

[shader("vertex")]
float4 vertexMain(uint vertexId : SV_VertexID) : SV_Position
{
    return fullscreenTriangle(vertexId).position;
}

[shader("fragment")]
float4 fragmentMain(float4 position : SV_Position) : SV_Target0
{
    float2 parameters = atmosphereTransmittanceParameters(Atmosphere, position.xy / float2(256.0, 64.0));
    float3 direction = atmosphereUnoccludedTransmittanceDirection(Atmosphere, parameters.x, parameters.y);
    return float4(atmosphereTransmittanceIntegral(Atmosphere, float3(0.0, parameters.x, 0.0), direction), 1.0);
}
