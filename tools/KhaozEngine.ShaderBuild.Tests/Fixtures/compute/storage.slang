struct Settings { float4 Value; };

[[vk::binding(0, 0)]] ConstantBuffer<Settings> Config;
[[vk::binding(1, 0)]] Texture2D<float4> Source;
[[vk::binding(2, 0)]] SamplerState LinearSampler;
[[vk::binding(3, 0)]] RWByteAddressBuffer Output;
[[vk::binding(0, 1)]] ByteAddressBuffer Input;
[[vk::binding(1, 1)]] WTexture2DArray<float4> Image;

[shader("compute")]
[numthreads(GROUP_X, 4, 2)]
void computeMain(uint3 threadId : SV_DispatchThreadID)
{
    uint address = threadId.x * 16u;
    let value = Config.Value + Source.SampleLevel(LinearSampler, float2(0.5), 0) + asfloat(Input.Load4(address));
    Output.Store4(address, asuint(value));
    Image.Store(threadId, value);
}
