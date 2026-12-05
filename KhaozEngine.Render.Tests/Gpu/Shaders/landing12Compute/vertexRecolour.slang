[[vk::binding(0, 0)]] RWByteAddressBuffer EntryBuf;

[shader("compute")]
[numthreads(4, 1, 1)]
void computeMain(uint3 threadId : SV_DispatchThreadID)
{
    uint i = threadId.x;
    if (i < 3u)
        EntryBuf.Store4((3u + i) * 32u + 16u, asuint(float4(0, 0, 1, 1)));
}
