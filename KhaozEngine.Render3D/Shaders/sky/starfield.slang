import khaoz.fullscreen;

struct StarfieldParameters
{
    float4 BgColor;
    float4 Res;
};

[[vk::binding(0, 0)]] ConstantBuffer<StarfieldParameters> Starfield;

[shader("vertex")]
float4 vertexMain(uint vertexId : SV_VertexID) : SV_Position
{
    return float4(fullscreenTriangle(vertexId).position.xy, 1.0, 1.0);
}

float starHash(float2 cell)
{
    return frac(sin(dot(cell, float2(127.1, 311.7))) * 43758.5453);
}

[shader("fragment")]
float4 fragmentMain(float4 position : SV_Position) : SV_Target0
{
    float2 uv = position.xy * Starfield.Res.xy;
    float2 cell = floor(uv * float2(220.0, 124.0));
    float star = step(0.992, starHash(cell)) * (0.55 + 0.45 * starHash(cell + 3.7));
    return float4(Starfield.BgColor.rgb + star, 1.0);
}
