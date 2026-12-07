struct ReduceParams { uint Count; uint Pad0; uint Pad1; uint Pad2; };

[[vk::binding(0, 0)]] ConstantBuffer<ReduceParams> Params;
[[vk::binding(1, 0)]] RWByteAddressBuffer SrcBuf;
[[vk::binding(2, 0)]] RWByteAddressBuffer DstBuf;

groupshared uint Partial[256];

[shader("compute")]
[numthreads(256, 1, 1)]
void computeMain(uint3 threadId : SV_DispatchThreadID, uint lane : SV_GroupIndex, uint3 groupId : SV_GroupID)
{
    uint value = 0u;
    if (threadId.x < Params.Count)
        value = SrcBuf.Load(threadId.x * 4u);
    Partial[lane] = value;
    GroupMemoryBarrierWithGroupSync();

    for (uint span = 128u; span > 0u; span >>= 1u)
    {
        if (lane < span)
            Partial[lane] += Partial[lane + span];
        GroupMemoryBarrierWithGroupSync();
    }

    if (lane == 0u)
        DstBuf.Store(groupId.x * 4u, Partial[0]);
}
