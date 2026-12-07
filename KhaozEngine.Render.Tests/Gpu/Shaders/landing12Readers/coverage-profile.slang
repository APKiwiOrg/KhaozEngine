[[vk::binding(0, 0)]] RWByteAddressBuffer OutputBuf;

uint leaf(inout uint value)
{
    return value + 1u;
}

uint covExactWorker(uint value)
{
    for (uint i = 0u; i < 3u; i++)
        value = leaf(value);
    return value;
}

[shader("compute")]
[numthreads(64, 1, 1)]
void computeMain(uint3 threadId : SV_DispatchThreadID)
{
    uint i = threadId.x;
    if (i >= COVERAGE_EXTENT) return;
    uint done = covExactWorker(i);
    OutputBuf.Store(i * 4u, leaf(done));
}
