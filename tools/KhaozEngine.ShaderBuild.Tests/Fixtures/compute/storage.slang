struct Settings { float4 Value; };

[[vk::binding(0, 0)]] ConstantBuffer<Settings> Config;
[[vk::binding(1, 0)]] Texture2D<float4> Source;
[[vk::binding(2, 0)]] SamplerState LinearSampler;
[[vk::binding(3, 0)]] RWStructuredBuffer<float4> Output;
[[vk::binding(0, 1)]] StructuredBuffer<float4> Input;
[[vk::binding(1, 1)]] WTexture2DArray<float4> Image;

[shader("compute")]
[numthreads(GROUP_X, 4, 2)]
void computeMain(uint3 threadId : SV_DispatchThreadID)
{
    let value = Config.Value + Source.SampleLevel(LinearSampler, float2(0.5), 0) + Input[threadId.x];
    Output[threadId.x] = value;
    Image.Store(threadId, value);
}
