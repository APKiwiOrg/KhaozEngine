[[vk::binding(0, 0)]] ByteAddressBuffer InputWords;
[[vk::binding(1, 0)]] RWByteAddressBuffer OutputWords;

[shader("compute")]
[numthreads(1, 1, 1)]
void controlCompute()
{
    OutputWords.Store(0u, InputWords.Load(0u) + 1u);
}
