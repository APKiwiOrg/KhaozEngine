struct Parameters
{
    float4 Tint;
};

[[vk::binding(0, 0)]] ConstantBuffer<Parameters> Params;
[[vk::binding(1, 0)]] [[vk::image_format("rgba8")]] WTexture2D<float4> Out;
[[vk::binding(2, 0)]] Texture2D<float4> Src;
[[vk::binding(3, 0)]] SamplerState Samp;

[shader("compute")]
[numthreads(8, 8, 1)]
void computeMain(uint3 threadId : SV_DispatchThreadID)
{
    Out.Store(threadId.xy, Src.SampleLevel(Samp, float2(0.5), 0.0) * Params.Tint);
}
