[[vk::binding(0, 0)]] ByteAddressBuffer InputWords;
[[vk::binding(1, 0)]] RWByteAddressBuffer OutputWords;

[shader("compute")]
[numthreads(256, 1, 1)]
void controlCompute(uint3 threadId : SV_DispatchThreadID)
{
    uint i = threadId.x + threadId.y * 262144u;
    OutputWords.Store(i * 4u, InputWords.Load(i * 4u) ^ 0xa5a5a5a5u);
}
