[[vk::binding(0, 0)]] RWByteAddressBuffer Values;

[shader("compute")]
[numthreads(64, 1, 1)]
void doubleMain(uint3 threadId : SV_DispatchThreadID)
{
    uint at = threadId.x * 4u;
    Values.Store(at, asuint(asfloat(Values.Load(at)) * 2.0));
}

[shader("compute")]
[numthreads(64, 1, 1)]
void writeMain(uint3 threadId : SV_DispatchThreadID)
{
    Values.Store(threadId.x * 4u, asuint(1.0));
}
