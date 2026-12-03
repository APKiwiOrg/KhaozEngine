[[vk::binding(0, 0)]] ByteAddressBuffer Input;
[[vk::binding(1, 0)]] RWByteAddressBuffer Output;

[shader("compute")]
[numthreads(1, 1, 1)]
void computeMain()
{
    Output.Store(0, Input.Load(0) + 1u);
}
