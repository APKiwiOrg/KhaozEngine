[[vk::binding(0, 0)]] ByteAddressBuffer Input;
[[vk::binding(1, 0)]] RWByteAddressBuffer Output;

[shader("compute")]
[numthreads(8, 4, 2)]
void computeMain(uint3 threadId : SV_DispatchThreadID)
{
    uint offset = threadId.x * 16u;
    float3 values = asfloat(Input.Load3(offset));
    float product = values.x * values.y;
    Output.Store(offset, asuint(product + values.z));
}
