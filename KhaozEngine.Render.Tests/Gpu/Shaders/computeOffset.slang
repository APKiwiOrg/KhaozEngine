struct Words { uint4 Value; };

[[vk::binding(0, 0)]] ConstantBuffer<Words> Fixed;
[[vk::binding(1, 0)]] ConstantBuffer<Words> Window;
[[vk::binding(2, 0)]] RWByteAddressBuffer Output;

[shader("compute")]
[numthreads(1, 1, 1)]
void computeMain()
{
    Output.Store(0, Fixed.Value.x + Window.Value.x);
}
