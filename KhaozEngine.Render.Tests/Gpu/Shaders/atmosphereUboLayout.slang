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
    switch (int(position.x))
    {
    case 0: return Atmosphere.Planet;
    case 1: return Atmosphere.Rayleigh;
    case 2: return Atmosphere.Mie;
    case 3: return Atmosphere.Ozone;
    case 4: return Atmosphere.GroundHaze;
    case 5: return Atmosphere.Sun;
    case 6: return Atmosphere.Moon;
    case 7: return Atmosphere.Tint;
    case 8: return Atmosphere.Floors;
    case 9: return Atmosphere.Camera;
    case 10: return Atmosphere.Origin;
    case 11: return Atmosphere.SunT;
    case 12: return Atmosphere.MoonT;
    case 13: return Atmosphere.Right;
    case 14: return Atmosphere.Up;
    case 15: return Atmosphere.Back;
    case 16: return Atmosphere.Ray;
    case 17: return Atmosphere.Res;
    case 18: return Atmosphere.Tone;
    case 19: return Atmosphere.NightTint;
    case 20: return Atmosphere.FogScatter;
    case 21: return Atmosphere.FogSource;
    case 22: return Atmosphere.FogHorizon;
    case 23: return Atmosphere.FogShadow;
    default: return float4(0.0);
    }
}
