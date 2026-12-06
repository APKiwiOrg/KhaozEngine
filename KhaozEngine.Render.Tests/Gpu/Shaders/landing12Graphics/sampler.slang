import khaoz.fullscreen;

[[vk::binding(0, 0)]] Texture2D<float4> Src;
[[vk::binding(1, 0)]] SamplerState Samp;

[shader("vertex")]
float4 vertexMain(uint vertexId : SV_VertexID) : SV_Position
{
    return fullscreenTriangle(vertexId).position;
}

[shader("fragment")]
float4 lodOneFragment() : SV_Target0
{
    return Src.SampleLevel(Samp, float2(0.5, 0.5), 1.0);
}

[shader("fragment")]
float4 wrapFragment() : SV_Target0
{
    return Src.Sample(Samp, float2(1.25, 0.5));
}
