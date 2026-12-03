struct ReduceParameters
{
    uint Count;
    uint Pad0;
    uint Pad1;
    uint Pad2;
};

[[vk::binding(0, 0)]] ConstantBuffer<ReduceParameters> Params;
[[vk::binding(1, 0)]] ByteAddressBuffer SrcBuf;
[[vk::binding(2, 0)]] RWByteAddressBuffer DstBuf;

groupshared uint Partials[256];

[shader("compute")]
[numthreads(256, 1, 1)]
void computeMain(uint3 threadId : SV_DispatchThreadID, uint lane : SV_GroupIndex, uint3 groupId : SV_GroupID)
{
    uint value = 0u;
    if (threadId.x < Params.Count)
        value = SrcBuf.Load(threadId.x * 4u);
    Partials[lane] = value;
    GroupMemoryBarrierWithGroupSync();

    for (uint distance = 128u; distance > 0u; distance >>= 1u)
    {
        if (lane < distance)
            Partials[lane] += Partials[lane + distance];
        GroupMemoryBarrierWithGroupSync();
    }

    if (lane == 0u)
        DstBuf.Store(groupId.x * 4u, Partials[0]);
}
