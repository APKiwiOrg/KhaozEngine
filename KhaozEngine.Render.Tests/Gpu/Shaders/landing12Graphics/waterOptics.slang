import khaoz.fullscreen;

[[vk::binding(0, 0)]] Texture2D<float4> Depths;
// Integer texel loads leave the sampler unused, but the pipeline layout reserves its slot.
[[vk::binding(1, 0)]] SamplerState DepthSampler;

[shader("vertex")]
FullscreenVaryings vertexMain(uint vertexId : SV_VertexID)
{
    return fullscreenTriangle(vertexId);
}

[shader("fragment")]
float4 fragmentMain(FullscreenVaryings input) : SV_Target0
{
    int corner = int(input.position.x);
    int2 at = int2((corner % 2) * 1023, (corner / 2) * 1023);
    float depth = Depths.Load(int3(at, 0)).r;
    return float4((depth + 1.0) / 101.0, 0.0, 0.0, 1.0);
}
