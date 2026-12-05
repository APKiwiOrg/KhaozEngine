[[vk::binding(0, 0)]] RWByteAddressBuffer Data;

[shader("compute")]
[numthreads(64, 1, 1)]
void computeMain(uint3 id : SV_DispatchThreadID)
{
    uint address = id.x * 4u;
#ifdef MULTIPLY_DATA
    Data.Store(address, Data.Load(address) * 2u);
#else
    Data.Store(address, id.x * 2u);
#endif
}
