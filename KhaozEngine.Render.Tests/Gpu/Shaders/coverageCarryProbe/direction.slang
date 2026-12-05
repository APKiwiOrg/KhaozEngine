import khaoz.coverageCarryArithmetic;

[[vk::binding(0, 0)]] ByteAddressBuffer InputBuf;
[[vk::binding(1, 0)]] RWByteAddressBuffer ResultBuf;


uint covWorkWord(uint word) { return ResultBuf.Load(word * 4u); }
void covStoreWork(uint word, uint value) { ResultBuf.Store(word * 4u, value); }
#include "carry-direction.slang"

[shader("compute")]
[numthreads(64, 1, 1)]
void computeMain(uint3 threadId : SV_DispatchThreadID) {
    if (threadId.x != 0u) return;
    float3 a = float3(asfloat(InputBuf.Load((0) * 4u)),asfloat(InputBuf.Load((1) * 4u)),asfloat(InputBuf.Load((2) * 4u)));
    float3 b = float3(asfloat(InputBuf.Load((3) * 4u)),asfloat(InputBuf.Load((4) * 4u)),asfloat(InputBuf.Load((5) * 4u)));
    float3 c = float3(asfloat(InputBuf.Load((6) * 4u)),asfloat(InputBuf.Load((7) * 4u)),asfloat(InputBuf.Load((8) * 4u)));
    float3 result = covRecoverDirection(a,InputBuf.Load((9) * 4u) != 0u,b,c,InputBuf.Load((10) * 4u) != 0u);
    ResultBuf.Store((0) * 4u, asuint(result.x)); ResultBuf.Store((1) * 4u, asuint(result.y)); ResultBuf.Store((2) * 4u, asuint(result.z));
}
