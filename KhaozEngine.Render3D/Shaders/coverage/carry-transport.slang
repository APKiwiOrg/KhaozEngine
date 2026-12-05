import khaoz.coverageCarryArithmetic;
import khaoz.coverageCarryScalar;

[[vk::binding(0, 0)]] ByteAddressBuffer CovStaticBuf;
[[vk::binding(1, 0)]] ByteAddressBuffer CovFrameBuf;
[[vk::binding(2, 0)]] RWByteAddressBuffer CovWorkBuf;
[[vk::binding(3, 0)]] RWByteAddressBuffer CovResultsBuf;
[[vk::binding(4, 0)]] ByteAddressBuffer CarryTableBuf;

#define CARRY_STRIDE_WORD 3u
#include "carry-data.slang"
#include "carry-direction.slang"

float covWeighted(float a, float b, float c, float3 weights) {
    return covAdd(covAdd(covMul(a,weights.x),covMul(b,weights.y)),covMul(c,weights.z));
}
bool covDirection(float3 a, float3 b, float3 c, float3 weights, out float3 unit) {
    float3 x = covNativeMul(a, weights.x), y = covNativeMul(b, weights.y), z = covNativeMul(c, weights.z);
    float3 sum = covNativeAdd(covNativeAdd(x, y), z), magnitude = covNativeAdd(covNativeAdd(abs(x), abs(y)), abs(z));
    unit = float3(0.0, 0.0, 0.0);
    if (!covDirectionFinite3(sum) || !covDirectionFinite3(magnitude)) return false;
    if (covDirectionZero(magnitude)) { unit = sum; return true; }
    float squared = covDirectionDot3(sum,sum), magnitudeSquared = covDirectionDot3(magnitude,magnitude);
    float threshold = covNativeMul(magnitudeSquared, asfloat(0x26800000u));
    if (!covDirectionFinite(squared) || !covDirectionFinite(magnitudeSquared) || !(squared > threshold)) return false;
    return covDirectionUnit(sum,unit) == 0u;
}
void carryAttributes() {
    uint f = covFrame(), w = covFrameWord(f+1u), i = carryIndex();
    if (i >= covFrameWord(f+6u)) return;
    uint h = covFrameWord(f), r = covTable(h,12u)+i*10u;
    if (int(covStaticWord(r+1u)) >= 0) return;
    uint tri = covTable(h,16u)+covStaticWord(r)*8u, source = covRow(w,2u), weightsAt = covTable(h,26u)+i*3u;
    uint a = source+covStaticWord(tri+5u)*16u, b = source+covStaticWord(tri+6u)*16u, c = source+covStaticWord(tri+7u)*16u;
    float3 weights = float3(covRead(covStaticWord(weightsAt)),covRead(covStaticWord(weightsAt+1u)),covRead(covStaticWord(weightsAt+2u)));
    uint target = covRow(w,4u)+i*16u, positionGroup = covStaticWord(r+6u);
    [loop] for (uint initialize = 0u; initialize < 16u; initialize++) covStoreWork(target+initialize, 0u);
    uint recipe = covTable(h,22u)+positionGroup*7u, positionWeights = covTable(h,24u)+positionGroup*3u;
    uint pa = covStaticWord(recipe), pb = covStaticWord(recipe+1u), pc = covStaticWord(recipe+2u);
    uint wa = covStaticWord(recipe+3u), wb = covStaticWord(recipe+4u), wc = covStaticWord(recipe+5u);
    bool positionOriginal = wa == 12u || wb == 12u || wc == 12u;
    bool positionEdge = !positionOriginal && (wa == 0u || wb == 0u || wc == 0u);
    if (positionOriginal) pa = wa == 12u ? pa : (wb == 12u ? pb : pc);
    if (positionEdge) {
        if (wb == 0u) pb = pc;
        else if (wa == 0u) { pa = pb; pb = pc; }
        if (pa > pb) { uint swap = pa; pa = pb; pb = swap; }
    }
    float positionT = covRead(covStaticWord(covTable(h,28u)+positionGroup));
    uint positionAxis = 0u; bool positionPending = false;
    int direction = 0;
    uint field = 6u;
    bool pending = false;
    CovExactResult result = covExactResultZero();
    [loop] while (positionAxis < 3u || field < 12u) {
        CovExactJob job = covScalarJob(0.0,1.0,false);
        bool request = false;
        if (positionAxis < 3u) {
            if (positionPending) {
                float value = result.predicate.value;
                covStoreWork(target+positionAxis, asuint(value));
                positionAxis++; positionPending = false;
            }
            if (positionAxis < 3u) {
                float x = covRead(covWorkWord(source+pa*16u+positionAxis)), value = x;
                if (positionEdge) value = covAdd(covMul(x,covSub(1.0,positionT)),
                    covMul(covRead(covWorkWord(source+pb*16u+positionAxis)),positionT));
                else if (!positionOriginal) {
                    float sum = covAdd(covAdd(covMul(x,covRead(covStaticWord(positionWeights))),
                        covMul(covRead(covWorkWord(source+pb*16u+positionAxis)),covRead(covStaticWord(positionWeights+1u)))),
                        covMul(covRead(covWorkWord(source+pc*16u+positionAxis)),covRead(covStaticWord(positionWeights+2u))));
                    job = covScalarJob(sum,12.0,false); positionPending = true; request = true;
                }
                if (!request) {
                    covStoreWork(target+positionAxis, asuint(value));
                    positionAxis++;
                }
            }
        } else if (direction < 2) {
            uint offset = direction == 0 ? 3u : 12u;
            float3 value;
            bool accepted = covDirection(covDirectionRead3(a+offset),covDirectionRead3(b+offset),covDirectionRead3(c+offset),weights,value);
            value = covRecoverDirection(value,accepted,covDirectionRead3(a+offset),
                covStaticDirection3(covTable(h,8u)+covStaticWord(tri+5u)*20u+offset),direction == 1);
            if (direction == 0) covDirectionWrite3(target+3u,value);
            else {
                float handedness = 0.0;
                if (!covDirectionZero(value)) {
                    handedness = covWeighted(covRead(covWorkWord(a+15u)),covRead(covWorkWord(b+15u)),covRead(covWorkWord(c+15u)),weights);
                    handedness = covDirectionHandedness(handedness);
                    handedness = covLess(handedness,0.0) ? -1.0 : 1.0;
                } else value = float3(0.0, 0.0, 0.0);
                covDirectionWrite3(target+12u,value);
                covStoreWork(target+15u, asuint(handedness));
            }
            direction++;
        } else {
            if (pending) {
                float value = result.predicate.value;
                covStoreWork(target+field, asuint(value));
                field++; pending = false;
            }
            if (field < 12u) {
                float sum = covWeighted(covRead(covWorkWord(a+field)),covRead(covWorkWord(b+field)),covRead(covWorkWord(c+field)),weights);
                job = covScalarJob(sum,12.0,false); pending = true; request = true;
            }
        }
        if (request) result = covExactWorker(job);
    }
}
[shader("compute")]
[numthreads(64, 1, 1)]
void computeMain(uint3 threadId : SV_DispatchThreadID) {
    carryInvocation = threadId.x;
    uint f = covFrame(), w = covFrameWord(f+1u), i = carryIndex();
    if (i >= covFrameWord(f+6u)) return;
    uint h = covFrameWord(f), record = covVertex(h,i), before = covRow(w,4u)+i*16u;
    int original = int(covStaticWord(record+1u));
    if (original >= 0) {
        uint source = covRow(w,2u)+uint(original)*16u;
        [loop] for (uint field = 0u; field < 16u; field++) covStoreWork(before+field, covWorkWord(source+field));
    } else carryAttributes();
    float3 position = covWork3(before);
    uint group = covStaticWord(record+6u);
    int representative = int(CarryTableBuf.Load((group) * 4u));
    float full = covFrameWord(f+15u) != 0u ? 0.0 : covRead(CarryTableBuf.Load((covFrameWord(f+14u)+group) * 4u));
    if (covFrameWord(f+15u) == 0u && covStaticWord(record+9u) != 0u && representative >= 0 && !covEqual(full,0.0)) {
        uint rep = covVertex(h,uint(representative));
        int slot = covRegionSlot(f,int(covStaticWord(rep+8u)));
        if (slot >= 0) {
            uint command = covCommand(f,uint(slot));
            float weight = covRead(covFrameWord(command+3u));
            if (!covEqual(weight,0.0)) {
                int repSource = int(covStaticWord(rep+1u));
                float3 canonical = repSource >= 0 ? covWork3(covRow(w,2u)+uint(repSource)*16u)
                    : covWork3(before);
                float applied = covEqual(weight,1.0) ? full : covMul(weight,full);
                position = covMove(canonical,applied,covRecess(command));
            }
        }
    }
    covWrite3(covRow(w,8u)+i*16u,position);
    covStoreWork(covRow(w,44u)+i, covEqual3(position,covWork3(before)) ? 0u : 1u);
}
