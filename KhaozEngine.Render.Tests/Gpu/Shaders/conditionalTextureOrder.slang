import khaoz.fullscreen;

[[vk::binding(0, 0)]] Texture2D<float4> LowerTexture;
[[vk::binding(1, 0)]] SamplerState LowerSampler;
[[vk::binding(2, 0)]] Texture2D<float4> HigherTexture;
[[vk::binding(3, 0)]] SamplerState HigherSampler;

[shader("vertex")]
float4 vertexMain(uint vertexId : SV_VertexID) : SV_Position
{
    return fullscreenTriangle(vertexId).position;
}

[shader("fragment")]
float4 fragmentMain(float4 position : SV_Position) : SV_Target0
{
    float4 higher = 0.0;
    if (position.x >= 2.0)
        higher = HigherTexture.SampleLevel(HigherSampler, float2(1.25, 0.5), 0.0);
    float4 lower = LowerTexture.SampleLevel(LowerSampler, float2(1.25, 0.5), 0.0);
    return float4(lower.r, higher.g, lower.b + higher.b, 1.0);
}
