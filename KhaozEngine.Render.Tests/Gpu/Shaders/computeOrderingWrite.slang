[[vk::binding(0, 0)]] RWByteAddressBuffer ValueBuf;

[shader("compute")]
[numthreads(1, 1, 1)]
void computeMain()
{
    ValueBuf.Store4(0, asuint(float4(0, 0, 1, 1)));
}
