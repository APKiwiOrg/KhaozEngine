import khaoz.coverageCarryArithmetic;

[[vk::binding(0, 0)]] ByteAddressBuffer CovStaticBuf;
[[vk::binding(1, 0)]] ByteAddressBuffer CovFrameBuf;
[[vk::binding(2, 0)]] RWByteAddressBuffer CovWorkBuf;
[[vk::binding(3, 0)]] RWByteAddressBuffer CovResultsBuf;

#define CARRY_STRIDE_WORD 4u
#include "carry-data.slang"
#include "carry-direction.slang"
#include "carry-basis-data.slang"

[shader("compute")]
[numthreads(64, 1, 1)]
void computeMain(uint3 threadId : SV_DispatchThreadID) {
    carryInvocation = threadId.x;
    uint f = covFrame(), w = covFrameWord(f+1u), triangle = carryIndex();
    if (triangle >= covFrameWord(f+7u)) return;
    uint p = covNormalWork(w,triangle);
    covStoreWork(p+44u, 0u); covStoreWork(p+45u, 0u);
    uint h = covFrameWord(f), indices = covTable(h,20u)+triangle*3u;
    uint ai = covStaticWord(indices), bi = covStaticWord(indices+1u), ci = covStaticWord(indices+2u);
    if (!covMoved(w,ai) && !covMoved(w,bi) && !covMoved(w,ci)) return;
    uint before = covRow(w,4u), after = covRow(w,8u), a = ai*16u, b = bi*16u, c = ci*16u;
    float3 u = covDirectionSub(covWork3(before+b),covWork3(before+a)), v = covDirectionSub(covWork3(before+c),covWork3(before+a));
    float3 s = covDirectionSub(covWork3(after+b),covWork3(after+a)), t = covDirectionSub(covWork3(after+c),covWork3(after+a));
    float3 normal = covDirectionCross(u,v), finalNormal = covDirectionCross(s,t), n = 0.0f, m = 0.0f;
    uint code = covDirectionUnit(normal,n);
    if (code == 0u) code = covDirectionUnit(finalNormal,m);
    if (code == 0u) {
        float alignment = covDirectionDot3(normal,finalNormal);
        float beforeDet = covDirectionDot3(u,covDirectionCross(v,n)), afterDet = covDirectionDot3(s,covDirectionCross(t,m));
        float beforeScale = sqrt(covNativeMul(covDirectionDot3(u,u), covDirectionDot3(v,v))), afterScale = sqrt(covNativeMul(covDirectionDot3(s,s), covDirectionDot3(t,t)));
        float beforeThreshold = covNativeMul(beforeScale, 1e-12f), afterThreshold = covNativeMul(afterScale, 1e-12f);
        if (!covDirectionFinite(alignment) || !covDirectionFinite(beforeDet) || !covDirectionFinite(afterDet)
            || !covDirectionFinite(beforeScale) || !covDirectionFinite(afterScale)) code = 4u;
        else if (!(alignment > 0.0) || !(beforeDet > 0.0) || !(afterDet > 0.0)
            || beforeDet <= beforeThreshold || afterDet <= afterThreshold) code = 8u;
        if (code == 0u) {
            float3 bu = covNativeDiv(covDirectionCross(v,n), beforeDet), bv = covNativeDiv(covDirectionCross(n,u), beforeDet), bn = covNativeDiv(normal, beforeDet);
            float3 au = covNativeDiv(covDirectionCross(t,m), afterDet), av = covNativeDiv(covDirectionCross(m,s), afterDet), an = covNativeDiv(finalNormal, afterDet);
            if (!covDirectionFinite3(bu) || !covDirectionFinite3(bv) || !covDirectionFinite3(bn)
                || !covDirectionFinite3(au) || !covDirectionFinite3(av) || !covDirectionFinite3(an)) code = 4u;
            covDirectionWrite3(p+18u,bu); covDirectionWrite3(p+21u,bv); covDirectionWrite3(p+24u,bn);
            covDirectionWrite3(p+27u,au); covDirectionWrite3(p+30u,av); covDirectionWrite3(p+33u,an);
        }
    }
    if (code == 0u) {
        covDirectionWrite3(p,u); covDirectionWrite3(p+3u,v); covDirectionWrite3(p+6u,n);
        covDirectionWrite3(p+9u,s); covDirectionWrite3(p+12u,t); covDirectionWrite3(p+15u,m);
    }
    covStoreWork(p+44u, code); covStoreWork(p+45u, code == 0u ? 2u : 3u);
}
