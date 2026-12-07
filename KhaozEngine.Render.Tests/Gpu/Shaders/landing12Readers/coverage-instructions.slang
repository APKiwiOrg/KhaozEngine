[[vk::binding(0, 0)]] ByteAddressBuffer InputBuf;
[[vk::binding(1, 0)]] RWByteAddressBuffer OutputBuf;

[shader("compute")]
[numthreads(64, 1, 1)]
void computeMain(uint3 threadId : SV_DispatchThreadID)
{
    if (threadId.x != 0u) return;
#if defined(COVERAGE_VECTOR)
    float3 a = asfloat(InputBuf.Load3(0u));
    float3 b = asfloat(InputBuf.Load3(12u));
    float3 c = cross(a, b);
    float3 d = a * asfloat(InputBuf.Load(4u));
    OutputBuf.Store(0u, asuint(dot(a, b)));
    OutputBuf.Store3(4u, asuint(c));
    OutputBuf.Store3(16u, asuint(d));
#elif defined(COVERAGE_FLOAT_NOT_EQUAL)
    OutputBuf.Store(0u, uint(asfloat(InputBuf.Load(0u)) != asfloat(InputBuf.Load(4u))));
#else
    OutputBuf.Store(0u, uint(asint(InputBuf.Load(0u)) % asint(InputBuf.Load(4u))));
#endif
}
