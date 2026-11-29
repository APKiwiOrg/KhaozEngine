[[vk::binding(0, 0)]] [[vk::image_format("rgba16f")]] WTexture2DArray<float4> Output;

groupshared float4 Scratch[128];

[shader("compute")]
[numthreads(16, 4, 2)]
void computeMain(uint3 threadId : SV_DispatchThreadID, uint lane : SV_GroupIndex)
{
    Scratch[lane] = float4(threadId.x + 1, threadId.y + 20, threadId.z + 40, 3 * lane + 60);
    GroupMemoryBarrierWithGroupSync();
    let peer = Scratch[127 - lane];
    Output.Store(threadId, float4(peer.w + 1, peer.x * 2, peer.y - 11, peer.z + 5));
}
