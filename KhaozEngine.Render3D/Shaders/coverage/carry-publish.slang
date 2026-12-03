import khaoz.coverageCarryArithmetic;

[[vk::binding(0, 0)]] ByteAddressBuffer CovStaticBuf;
[[vk::binding(1, 0)]] ByteAddressBuffer CovFrameBuf;
[[vk::binding(2, 0)]] RWByteAddressBuffer CovWorkBuf;
[[vk::binding(3, 0)]] RWByteAddressBuffer CovResultsBuf;
[[vk::binding(4, 0)]] RWByteAddressBuffer CovCurrentBuf;

#define CARRY_STRIDE_WORD 3u
#include "carry-data.slang"

groupshared uint carryBounds[384];
uint carryOrdered(float value) {
    uint word = asuint(value);
    return (word & 0x80000000u) != 0u ? ~word : word ^ 0x80000000u;
}
[shader("compute")]
[numthreads(64, 1, 1)]
void computeMain(uint3 threadId : SV_DispatchThreadID, uint3 localId : SV_GroupThreadID) {
    carryInvocation = threadId.x;
    uint f = covFrame(), w = covFrameWord(f+1u), vertex = carryIndex(), lane = localId.x;
    uint r = covFrameWord(f+4u);
    bool live = vertex < covFrameWord(f+6u);
    uint3 ordered = uint3(0u, 0u, 0u);
    if (live) {
        uint selected = covRow(w,(covFrameWord(f+15u) != 0u || covCompletedFailure()) ? 4u : 10u)+vertex*16u;
        uint current = covFrameWord(f+2u)+vertex*16u;
        [loop] for (uint field = 0u; field < 16u; field++)
            CovCurrentBuf.Store((current+field) * 4u, covWorkWord(selected+field));
        float3 position = covWork3(selected);
        ordered = uint3(carryOrdered(position.x),carryOrdered(position.y),carryOrdered(position.z));
    }
    carryBounds[lane] = live ? ordered.x : 0xffffffffu;
    carryBounds[64u+lane] = live ? ordered.y : 0xffffffffu;
    carryBounds[128u+lane] = live ? ordered.z : 0xffffffffu;
    carryBounds[192u+lane] = live ? ordered.x : 0u;
    carryBounds[256u+lane] = live ? ordered.y : 0u;
    carryBounds[320u+lane] = live ? ordered.z : 0u;
    // All 64 lanes, including tails, execute every barrier. There is no return from this entry point.
    GroupMemoryBarrierWithGroupSync();
    [loop] for (uint step = 32u; step > 0u; step >>= 1u) {
        if (lane < step) {
            [loop] for (uint axis = 0u; axis < 6u; axis++) {
                uint at = axis*64u+lane, other = carryBounds[at+step];
                carryBounds[at] = axis < 3u ? min(carryBounds[at],other) : max(carryBounds[at],other);
            }
        }
        GroupMemoryBarrierWithGroupSync();
    }
    if (lane == 0u) {
        uint ignored;
        CovResultsBuf.InterlockedMin((r) * 4u, carryBounds[0], ignored); CovResultsBuf.InterlockedMin((r+1u) * 4u, carryBounds[64], ignored);
        CovResultsBuf.InterlockedMin((r+2u) * 4u, carryBounds[128], ignored); CovResultsBuf.InterlockedMax((r+3u) * 4u, carryBounds[192], ignored);
        CovResultsBuf.InterlockedMax((r+4u) * 4u, carryBounds[256], ignored); CovResultsBuf.InterlockedMax((r+5u) * 4u, carryBounds[320], ignored);
    }
    if (vertex == 0u) CovResultsBuf.Store((r+7u) * 4u, covFrameWord(f+13u));
}
