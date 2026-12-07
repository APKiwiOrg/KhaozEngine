import khaoz.fullscreen;

[[vk::binding(0, 0)]] Texture2D<float4> Depths;
// Integer texel loads leave the sampler unused, but the pipeline layout reserves its slot.
[[vk::binding(1, 0)]] SamplerState DepthSampler;

[shader("vertex")]
float4 vertexMain(uint vertexId : SV_VertexID) : SV_Position
{
    return fullscreenTriangle(vertexId).position;
}

[shader("fragment")]
float4 fragmentMain(float4 position : SV_Position) : SV_Target0
{
    int corner = int(position.x);
    int2 at = int2((corner % 2) * 1023, (corner / 2) * 1023);
    float depth = Depths.Load(int3(at, 0)).r;
    return float4((depth + 1.0) / 101.0, 0.0, 0.0, 1.0);
}
