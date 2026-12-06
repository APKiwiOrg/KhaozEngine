struct Parameters
{
    float4 Tint;
};

[[vk::binding(0, 0)]] ConstantBuffer<Parameters> Params;
[[vk::binding(1, 0)]] RWByteAddressBuffer Values;

[shader("compute")]
[numthreads(8, 4, 2)]
void computeMain(uint3 threadId : SV_DispatchThreadID)
{
    Values.Store4(threadId.x * 16u, asuint(Params.Tint));
}
