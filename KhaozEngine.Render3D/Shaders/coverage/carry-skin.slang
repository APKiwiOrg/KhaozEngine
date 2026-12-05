import khaoz.coverageCarryArithmetic;

[[vk::binding(0, 0)]] ByteAddressBuffer CovStaticBuf;
[[vk::binding(1, 0)]] ByteAddressBuffer CovFrameBuf;
[[vk::binding(2, 0)]] RWByteAddressBuffer CovWorkBuf;
[[vk::binding(3, 0)]] RWByteAddressBuffer CovResultsBuf;

#define CARRY_STRIDE_WORD 1u
#include "carry-data.slang"
#include "carry-direction.slang"

float covSkinLinear(float3 p, float a, float b, float c) {
    float result = covNativeAdd(covNativeAdd(covNativeMul(p.x, a), covNativeMul(p.y, b)), covNativeMul(p.z, c)); return result;
}
float3 covSkin3(uint start) {
    return float3(covRead(covStaticWord(start)),covRead(covStaticWord(start+1u)),covRead(covStaticWord(start+2u)));
}
float3 covSkinDirection3(uint start) {
    return float3(asfloat(covStaticWord(start)),asfloat(covStaticWord(start+1u)),asfloat(covStaticWord(start+2u)));
}
bool covSkinUnit(float3 value, float3 fallback, out float3 unit) {
    float squared = covDirectionDot3(value,value);
    unit = fallback;
    if (!covDirectionFinite3(value) || !covDirectionFinite(squared)) return false;
    float magnitude = sqrt(squared);
    if (magnitude > 1e-8) { unit = covNativeDiv(value, magnitude); }
    return covDirectionFinite3(unit);
}
float covBlend(uint palette, uint indices, float4 w, uint field) {
    float a = covRead(covFrameWord(palette+covStaticWord(indices)*16u+field));
    float b = covRead(covFrameWord(palette+covStaticWord(indices+1u)*16u+field));
    float c = covRead(covFrameWord(palette+covStaticWord(indices+2u)*16u+field));
    float d = covRead(covFrameWord(palette+covStaticWord(indices+3u)*16u+field));
    return covAdd(covAdd(covAdd(covMul(a,w.x),covMul(b,w.y)),covMul(c,w.z)),covMul(d,w.w));
}
[shader("compute")]
[numthreads(64, 1, 1)]
void computeMain(uint3 threadId : SV_DispatchThreadID) {
    carryInvocation = threadId.x;
    uint f = covFrame(), w = covFrameWord(f+1u), i = carryIndex();
    if (i >= covFrameWord(f+5u)) return;
    uint h = covFrameWord(f), s = covTable(h,8u)+i*20u, indices = covTable(h,10u)+i*4u, palette = f+16u;
    uint target = covRow(w,0u)+i*16u;
    float4 weights = float4(covRead(covStaticWord(s+16u)),covRead(covStaticWord(s+17u)),
        covRead(covStaticWord(s+18u)),covRead(covStaticWord(s+19u)));
    float total = covAdd(covAdd(covAdd(weights.x,weights.y),weights.z),weights.w);
    float3 p = covSkin3(s), originalNormal = covSkinDirection3(s+3u), originalTangent = covSkinDirection3(s+12u);
    bool hasTangent = !covDirectionFinite3(originalTangent) || covDirectionDot3(originalTangent,originalTangent) > 1e-12;
    // Dynamic buffer words are invocation-owned. Vector and matrix components remain constant-indexed.
    [loop] for (uint axis = 0u; axis < 3u; axis++) {
        float m0 = axis == 0u ? 1.0 : 0.0, m1 = axis == 1u ? 1.0 : 0.0, m2 = axis == 2u ? 1.0 : 0.0, m3 = 0.0;
        if (!covLess(total,1e-8)) {
            m0 = covBlend(palette,indices,weights,axis); m1 = covBlend(palette,indices,weights,4u+axis);
            m2 = covBlend(palette,indices,weights,8u+axis); m3 = covBlend(palette,indices,weights,12u+axis);
        }
        covStoreWork(target+axis, asuint(covAdd(covAdd(covAdd(covMul(p.x,m0),covMul(p.y,m1)),covMul(p.z,m2)),m3)));
        covStoreWork(target+3u+axis, asuint(covSkinLinear(originalNormal,m0,m1,m2)));
        covStoreWork(target+12u+axis, asuint(covSkinLinear(originalTangent,m0,m1,m2)));
    }
    bool absentTangent = covEqual3(originalTangent,float3(0.0, 0.0, 0.0));
    float3 n, t = absentTangent ? covSkin3(s+12u) : float3(0.0, 0.0, 0.0);
    bool valid = covSkinUnit(covDirectionRead3(target+3u),originalNormal,n);
    if (hasTangent) {
        bool tangentValid = covSkinUnit(covDirectionRead3(target+12u),originalTangent,t);
        t = covRecoverDirection(t,tangentValid,originalTangent,originalTangent,true);
    }
    n = covRecoverDirection(n,valid,originalNormal,originalNormal,false);
    t = covRecoverDirection(t,true,originalTangent,originalTangent,true);
    covDirectionWrite3(target+3u,n); covDirectionWrite3(target+12u,t);
    [loop] for (uint field = 6u; field < 12u; field++) covStoreWork(target+field, asuint(covRead(covStaticWord(s+field))));
    covStoreWork(target+15u, hasTangent || absentTangent ? asuint(covDirectionHandedness(covRead(covStaticWord(s+15u)))) : 0u);
}
