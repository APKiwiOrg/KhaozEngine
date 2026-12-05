import khaoz.coverageCarryArithmetic;

[[vk::binding(0, 0)]] RWByteAddressBuffer WorkBuf;

uint covWorkWord(uint word) { return WorkBuf.Load(word * 4u); }
void covStoreWork(uint word, uint value) { WorkBuf.Store(word * 4u, value); }
#include "carry-direction.slang"

[shader("compute")]
[numthreads(64, 1, 1)]
void computeMain(uint3 threadId : SV_DispatchThreadID) {
    if (threadId.x != 0u) return;
    float3 unit;
    float3 value = float3(asfloat(WorkBuf.Load((0) * 4u)),asfloat(WorkBuf.Load((1) * 4u)),asfloat(WorkBuf.Load((2) * 4u)));
    uint code = covDirectionUnit(value,unit);
    WorkBuf.Store((4) * 4u, asuint(unit.x)); WorkBuf.Store((5) * 4u, asuint(unit.y)); WorkBuf.Store((6) * 4u, asuint(unit.z));
    WorkBuf.Store((3) * 4u, code);
}
