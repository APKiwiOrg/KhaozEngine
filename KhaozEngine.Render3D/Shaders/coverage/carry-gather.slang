import khaoz.coverageCarryArithmetic;

[[vk::binding(0, 0)]] ByteAddressBuffer CovStaticBuf;
[[vk::binding(1, 0)]] ByteAddressBuffer CovFrameBuf;
[[vk::binding(2, 0)]] RWByteAddressBuffer CovWorkBuf;
[[vk::binding(3, 0)]] RWByteAddressBuffer CovResultsBuf;

#define CARRY_STRIDE_WORD 3u
#include "carry-data.slang"
#include "carry-direction.slang"
#include "carry-basis-data.slang"

void covPositionFailures() {
    uint f = covFrame(), w = covFrameWord(f+1u), vertex = carryIndex();
    uint ignored;
    uint r = covFrameWord(f+4u);
    [loop] for (uint source = vertex; source < covFrameWord(f+5u); source += covFrameWord(f+6u)) {
        if (!covFinite3(covWork3(covRow(w,0u)+source*16u))) CovResultsBuf.InterlockedOr((r+6u) * 4u, 4u, ignored);
    }
    if (!covFinite3(covWork3(covRow(w,4u)+vertex*16u)) || !covFinite3(covWork3(covRow(w,8u)+vertex*16u)))
        CovResultsBuf.InterlockedOr((r+6u) * 4u, 4u, ignored);
    uint h = covFrameWord(f), record = covVertex(h,vertex);
    int original = int(covStaticWord(record+1u));
    if (original >= 0) {
        uint recipe = covTable(h,22u)+covStaticWord(record+6u)*7u;
        uint a = covStaticWord(recipe), b = covStaticWord(recipe+1u), c = covStaticWord(recipe+2u);
        uint canonical = covStaticWord(recipe+3u) == 12u ? a : (covStaticWord(recipe+4u) == 12u ? b : c);
        if (!covEqual3(covWork3(covRow(w,0u)+uint(original)*16u),covWork3(covRow(w,0u)+canonical*16u)))
            CovResultsBuf.InterlockedOr((r+6u) * 4u, 8u, ignored);
    }
}

[shader("compute")]
[numthreads(64, 1, 1)]
void computeMain(uint3 threadId : SV_DispatchThreadID) {
    carryInvocation = threadId.x;
    uint f = covFrame(), w = covFrameWord(f+1u), vertex = carryIndex();
    if (vertex >= covFrameWord(f+6u)) return;
    covPositionFailures();
    if (covFrameWord(f+15u) != 0u) return;
    uint h = covFrameWord(f), before = covRow(w,4u), record = before+vertex*16u;
    uint candidate = covRow(w,10u)+vertex*16u;
    bool moved = covMoved(w,vertex);
    float3 normal = covDirectionRead3(record+3u), tangent = covDirectionRead3(record+12u);
    [loop] for (int direction = 0; direction < 2; direction++) {
        bool isTangent = direction == 1;
        float3 uncovered = isTangent ? tangent : normal, value = uncovered;
        bool valid = covDirectionFinite3(value);
        if (moved && !covDirectionZero(uncovered)) {
            uint group = isTangent ? vertex : covStaticWord(covVertex(h,vertex)+7u);
            uint offsets = covTable(h,isTangent ? 36u : 40u), corners = covTable(h,isTangent ? 38u : 42u);
            uint cursor = covStaticWord(offsets+group), end = covStaticWord(offsets+group+1u);
            float3 sum = float3(0.0, 0.0, 0.0); valid = true;
            [loop] while (cursor < end && valid) {
                uint corner = covStaticWord(corners+cursor), member = covStaticWord(covTable(h,20u)+corner); cursor++;
                if (!covMoved(w,member)) continue;
                float3 original = covDirectionRead3(before+member*16u+(isTangent ? 12u : 3u));
                if (covDirectionZero(original)) continue;
                uint p = covNormalWork(w,corner/3u);
                if (covWorkWord(p+45u) != 2u) { valid = false; continue; }
                float3 transformed;
                if (isTangent) transformed = covCombine(covDirectionRead3(p+9u),covDirectionDot3(covDirectionRead3(p+18u),original),
                    covDirectionRead3(p+12u),covDirectionDot3(covDirectionRead3(p+21u),original),covDirectionRead3(p+15u),covDirectionDot3(covDirectionRead3(p+24u),original));
                else transformed = covCombine(covDirectionRead3(p+27u),covDirectionDot3(covDirectionRead3(p),original),
                    covDirectionRead3(p+30u),covDirectionDot3(covDirectionRead3(p+3u),original),covDirectionRead3(p+33u),covDirectionDot3(covDirectionRead3(p+6u),original));
                float3 unit; valid = covDirectionUnit(transformed,unit) == 0u;
                if (valid) { sum = covNativeAdd(sum, unit); valid = covDirectionFinite3(sum); }
            }
            if (valid) valid = covDirectionUnit(sum,value) == 0u;
        }
        value = covRecoverDirection(value,valid,uncovered,covAuthoredDirection(h,vertex,isTangent),isTangent);
        if (isTangent) tangent = value; else normal = value;
    }
    float3 position = moved ? covWork3(covRow(w,8u)+vertex*16u) : covWork3(record);
    [loop] for (uint field = 0u; field < 16u; field++) {
        uint word = covWorkWord(record+field);
        if (moved && field < 3u) word = asuint(covF(field == 0u ? position.x : (field == 1u ? position.y : position.z)));
        else if (field >= 3u && field < 6u) word = asuint(field == 3u ? normal.x : (field == 4u ? normal.y : normal.z));
        else if (field >= 12u && field < 15u) word = asuint(field == 12u ? tangent.x : (field == 13u ? tangent.y : tangent.z));
        else if (field == 15u) word = asuint(covDirectionHandedness(asfloat(word)));
        covStoreWork(candidate+field, word);
    }
}
