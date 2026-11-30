module "khaoz.wateropticsorientation";

import khaoz.waterbinary32;

// The narrow path bounds each six-product magnitude sum below 2^128. The wide path streams 576 bits.
// 512 is outside the finite product-shift range 0..506 and marks an exact zero product.
int opticsProductShift(uint a, uint b) {
    if ((a & 0x7fffffffu) == 0u || (b & 0x7fffffffu) == 0u) return 512;
    return int(max((a >> 23u) & 255u,1u)+max((b >> 23u) & 255u,1u))-2;
}

public int opticsOrientBaseShift(uint2 a, uint2 b, uint2 p) {
    int3 x = int3(opticsProductShift(b.x,p.y),opticsProductShift(b.x,a.y),opticsProductShift(a.x,p.y));
    int3 y = int3(opticsProductShift(b.y,p.x),opticsProductShift(b.y,a.x),opticsProductShift(a.y,p.x));
    int3 lo = min(x,y), hi = max(x & int3(511),y & int3(511));
    int smallest = min(lo.x,min(lo.y,lo.z)), largest = max(hi.x,max(hi.y,hi.z));
    if (smallest == 512) return 0;
    return largest-smallest <= 77 ? smallest : -1;
}

void opticsNarrowAdd(inout uint4 sum, uint4 value) {
    uint4 joined = sum+value;
    uint4 carry = uint4(joined < sum);
    joined.y += carry.x;
    carry.y |= joined.y < carry.x ? 1u : 0u;
    joined.z += carry.y;
    carry.z |= joined.z < carry.y ? 1u : 0u;
    joined.w += carry.z;
    sum = joined;
}

void opticsNarrowProduct(inout uint4 positive, inout uint4 negative, uint a, uint b, bool minus, int baseShift) {
    uint ae = (a >> 23u) & 255u, be = (b >> 23u) & 255u;
    uint am = (a & 0x7fffffu) | (ae == 0u ? 0u : 0x800000u);
    uint bm = (b & 0x7fffffu) | (be == 0u ? 0u : 0x800000u);
    if (am == 0u || bm == 0u) return;
    int shift = int(max(ae,1u)+max(be,1u))-2-baseShift;
    int word = shift/32;
    uint offset = uint(shift%32);
    uint2 product = opticsProduct24(am,bm);
    uint low = product.x << offset;
    uint middle = offset == 0u ? product.y : (product.y << offset) | (product.x >> (32u-offset));
    uint high = offset == 0u ? 0u : product.y >> (32u-offset);
    // word is 0, 1 or 2. In word 2, offset <= 13 makes high exactly zero.
    uint4 value = word == 0 ? uint4(low,middle,high,0u)
        : word == 1 ? uint4(0u,low,middle,high) : uint4(0u,0u,low,middle);
    bool neg = minus != (((a ^ b) & 0x80000000u) != 0u);
    if (neg) opticsNarrowAdd(negative,value);
    else opticsNarrowAdd(positive,value);
}

public int opticsOrientNarrow(uint2 a, uint2 b, uint2 p, int baseShift) {
    uint4 positive = uint4(0u), negative = uint4(0u);
    // Retain one product body with the same term and accumulator order as the wide path.
    [loop] for (int term = 0; term < 6; term++) {
        uint left, right;
        bool minus;
        if (term == 0) { left = b.x; right = p.y; minus = false; }
        else if (term == 1) { left = b.x; right = a.y; minus = true; }
        else if (term == 2) { left = a.x; right = p.y; minus = true; }
        else if (term == 3) { left = b.y; right = p.x; minus = true; }
        else if (term == 4) { left = b.y; right = a.x; minus = false; }
        else { left = a.y; right = p.x; minus = false; }
        opticsNarrowProduct(positive,negative,left,right,minus,baseShift);
    }
    for (int i = 3; i >= 0; i--) {
        if (positive[i] > negative[i]) return 1;
        if (positive[i] < negative[i]) return -1;
    }
    return 0;
}

public int opticsOrientWide(uint2 a, uint2 b, uint2 p) {
    uint4 products[6];
    // Cache each exact product once, in the original signed operand order.
    [loop] for (int term = 0; term < 6; term++) {
        uint left, right;
        bool minus;
        if (term == 0) { left = b.x; right = p.y; minus = false; }
        else if (term == 1) { left = b.x; right = a.y; minus = true; }
        else if (term == 2) { left = a.x; right = p.y; minus = true; }
        else if (term == 3) { left = b.y; right = p.x; minus = true; }
        else if (term == 4) { left = b.y; right = a.x; minus = false; }
        else { left = a.y; right = p.x; minus = false; }
        uint ae = (left >> 23u) & 255u, be = (right >> 23u) & 255u;
        uint am = (left & 0x7fffffu) | (ae == 0u ? 0u : 0x800000u);
        uint bm = (right & 0x7fffffu) | (be == 0u ? 0u : 0x800000u);
        uint shift = max(ae,1u)+max(be,1u)-2u;
        uint offset = shift & 31u;
        // Safe even if selections evaluate both operands. No shift by 32.
        uint spill = (32u-offset) & 31u;
        uint2 product = opticsProduct24(am,bm);
        uint low = product.x << offset;
        uint middle = (product.y << offset) | (offset == 0u ? 0u : product.x >> spill);
        uint high = offset == 0u ? 0u : product.y >> spill;
        bool neg = minus != (((left ^ right) & 0x80000000u) != 0u);
        products[term] = uint4(low,middle,high,(shift >> 5u) | (neg ? 16u : 0u));
    }
    uint positiveCarry = 0u, negativeCarry = 0u;
    int comparison = 0;
    // Normalize both unsigned sums in base 2^32. Each outgoing carry is at most 5.
    [loop] for (int word = 0; word < 18; word++) {
        uint positive = positiveCarry, negative = negativeCarry;
        uint positiveOverflow = 0u, negativeOverflow = 0u;
        [loop] for (int term = 0; term < 6; term++) {
            uint4 product = products[term];
            int delta = word-int(product.w & 15u);
            uint digit = delta == 0 ? product.x : delta == 1 ? product.y : delta == 2 ? product.z : 0u;
            if ((product.w & 16u) != 0u) {
                uint next = negative+digit;
                negativeOverflow += next < negative ? 1u : 0u;
                negative = next;
            } else {
                uint next = positive+digit;
                positiveOverflow += next < positive ? 1u : 0u;
                positive = next;
            }
        }
        positiveCarry = positiveOverflow;
        negativeCarry = negativeOverflow;
        // Higher normalized words dominate every lower difference. Never return early.
        if (positive != negative) comparison = positive > negative ? 1 : -1;
    }
    // Six magnitudes total below 2^557, so both final carries are zero after 576 bits.
    return comparison;
}

public int opticsOrient(uint2 a, uint2 b, uint2 p) {
    int baseShift = opticsOrientBaseShift(a,b,p);
    if (baseShift >= 0) return opticsOrientNarrow(a,b,p,baseShift);
    return opticsOrientWide(a,b,p);
}
