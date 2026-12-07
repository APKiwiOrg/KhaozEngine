[[vk::binding(0, 0)]] RWByteAddressBuffer Values;

[shader("compute")]
[numthreads(1024, 1, 1)]
void computeMain(uint3 threadId : SV_DispatchThreadID)
{
    Values.Store(threadId.x * 4u, asuint(1.0f));
}
