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
    float radius = Atmosphere.Planet.x + Atmosphere.Camera.w;
    float3 p = float3(0.0, radius, 0.0);
    float3 d = atmosphereSkyDirection(Atmosphere, float2(96.5 / 192.0, 54.5 / 108.0), radius);
    float start, end;
    bool groundHit;
    atmosphereScatteringInterval(Atmosphere, p, d, start, end, groundHit);
    float tangent = -sqrt((radius - Atmosphere.Planet.x) * (radius + Atmosphere.Planet.x));
    return float4((length(p) - radius) * 1000.0, (dot(p, d) - tangent) * 1000.0, groundHit ? 1.0 : 0.0, end);
}
