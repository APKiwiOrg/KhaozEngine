import khaoz.fullscreen;

struct CompositeParams
{
    float4 Params;
};

[[vk::binding(0, 0)]] Texture2D<float4> Src;
[[vk::binding(1, 0)]] Texture2D<float4> Bloom;
[[vk::binding(2, 0)]] SamplerState Samp;
[[vk::binding(3, 0)]] ConstantBuffer<CompositeParams> Composite;

[shader("vertex")]
FullscreenVaryings vertexMain(uint vertexId : SV_VertexID) { return fullscreenTriangle(vertexId); }

[shader("fragment")]
float4 fragmentMain(FullscreenVaryings input) : SV_Target0
{
    float4 src = Src.Sample(Samp, input.uv);
    // Bright extraction and the two blur passes leave Bloom vertically flipped relative to Src.
    float3 bloom = Bloom.Sample(Samp, float2(input.uv.x, 1.0 - input.uv.y)).rgb;
    return float4(src.rgb + bloom * Composite.Params.x, src.a);
}
