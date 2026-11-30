module "khaoz.wateropticstriangles";

import khaoz.waterbinary32;
import khaoz.wateropticsorientation;

public uint opticsScalar(Texture2D<float4> atlas, int width, int address) {
    return asuint(atlas.Load(int3(address % width, address / width, 0)).r);
}

int opticsAddress(Texture2D<float4> atlas, int width, int address) { return int(asfloat(opticsScalar(atlas, width, address))); }

bool opticsContains(Texture2D<float4> atlas, int width, int triangle, int edges, uint2 p) {
    [loop] for (int i = 0; i < 3; i++) {
        int reference = int(asfloat(opticsScalar(atlas, width, triangle+9+i)));
        int edge = edges+4*(abs(reference)-1);
        int sign = opticsOrient(uint2(opticsScalar(atlas, width, edge),opticsScalar(atlas, width, edge+1)),
            uint2(opticsScalar(atlas, width, edge+2),opticsScalar(atlas, width, edge+3)),p);
        if (reference > 0 ? sign < 0 : sign > 0) return false;
    }
    return true;
}

uint opticsInterpolate(Texture2D<float4> atlas, int width, int triangle, uint2 p) {
    uint3 a = uint3(opticsScalar(atlas, width, triangle),opticsScalar(atlas, width, triangle+1),opticsScalar(atlas, width, triangle+2));
    uint3 b = uint3(opticsScalar(atlas, width, triangle+3),opticsScalar(atlas, width, triangle+4),opticsScalar(atlas, width, triangle+5));
    uint3 c = uint3(opticsScalar(atlas, width, triangle+6),opticsScalar(atlas, width, triangle+7),opticsScalar(atlas, width, triangle+8));
    if ((a.z == b.z && a.z == c.z) || ((a.z | b.z | c.z) & 0x7fffffffu) == 0u) return a.z;
    // Keep one body per operation when the target compiler inlines the interpolation.
    uint dx = 0u, dz = 0u, ex = 0u, ez = 0u, px = 0u, pz = 0u;
    uint first = 0u, second = 0u, det = 0u, bn = 0u, cn = 0u;
    uint wb = 0u, wc = 0u, db = 0u, dc = 0u, depthBits = 0u;
    [loop] for (uint step = 0u; step < 23u; step++) {
        uint left = 0u, right = 0u;
        int operation = 0, destination = int(step);
        switch (step) {
            case 0u: left = b.x; right = a.x^0x80000000u; break;
            case 1u: left = b.y; right = a.y^0x80000000u; break;
            case 2u: left = c.x; right = a.x^0x80000000u; break;
            case 3u: left = c.y; right = a.y^0x80000000u; break;
            case 4u: left = p.x; right = a.x^0x80000000u; break;
            case 5u: left = p.y; right = a.y^0x80000000u; break;
            case 6u: left = dx; right = ez; operation = 1; destination = 6; break;
            case 7u: left = dz; right = ex; operation = 1; destination = 7; break;
            case 8u: left = first; right = second^0x80000000u; destination = 8; break;
            case 9u: left = px; right = ez; operation = 1; destination = 6; break;
            case 10u: left = pz; right = ex; operation = 1; destination = 7; break;
            case 11u: left = first; right = second^0x80000000u; destination = 9; break;
            case 12u: left = dx; right = pz; operation = 1; destination = 6; break;
            case 13u: left = dz; right = px; operation = 1; destination = 7; break;
            case 14u: left = first; right = second^0x80000000u; destination = 10; break;
            case 15u: left = bn; right = det; operation = 2; destination = 11; break;
            case 16u: left = cn; right = det; operation = 2; destination = 12; break;
            case 17u: left = b.z; right = a.z^0x80000000u; destination = 13; break;
            case 18u: left = c.z; right = a.z^0x80000000u; destination = 14; break;
            case 19u: left = wb; right = db; operation = 1; destination = 6; break;
            case 20u: left = a.z; right = first; destination = 15; break;
            case 21u: left = wc; right = dc; operation = 1; destination = 6; break;
            case 22u: left = depthBits; right = first; destination = 15; break;
        }
        uint result;
        if (operation == 0) result = opticsAdd(left,right);
        else if (operation == 1) result = opticsMul(left,right);
        else result = opticsDiv(left,right);
        // Literal destinations let the compiler carry independent scalar registers through the loop.
        dx = destination == 0 ? result : dx;
        dz = destination == 1 ? result : dz;
        ex = destination == 2 ? result : ex;
        ez = destination == 3 ? result : ez;
        px = destination == 4 ? result : px;
        pz = destination == 5 ? result : pz;
        first = destination == 6 ? result : first;
        second = destination == 7 ? result : second;
        det = destination == 8 ? result : det;
        bn = destination == 9 ? result : bn;
        cn = destination == 10 ? result : cn;
        wb = destination == 11 ? result : wb;
        wc = destination == 12 ? result : wc;
        db = destination == 13 ? result : db;
        dc = destination == 14 ? result : dc;
        depthBits = destination == 15 ? result : depthBits;
    }
    return depthBits;
}

uint opticsUnit(uint value) {
    return (value & 0x80000000u) != 0u ? 0u : min(value,0x3f800000u);
}

public bool tryOpticsTriangle(Texture2D<float4> atlas, int width, float2 inverseExtent, uint2 p, out float depth) {
    int columns = opticsAddress(atlas, width, 1), rows = opticsAddress(atlas, width, 2);
    // The reciprocal and the two rounded bin products fit the CPU certificate's outward 4u support.
    uint mappedU = 0u, mappedV = 0u;
    int column = 0, row = 0;
    [loop] for (int step = 0; step < 4; step++) {
        uint left, right;
        if (step == 0) { left = p.x; right = asuint(inverseExtent.x); }
        else if (step == 1) { left = p.y; right = asuint(inverseExtent.y); }
        else if (step == 2) { left = mappedU; right = asuint(float(columns)); }
        else { left = mappedV; right = asuint(float(rows)); }
        uint result = opticsMul(left,right);
        if (step == 0) mappedU = opticsUnit(result);
        else if (step == 1) mappedV = opticsUnit(result);
        else if (step == 2) column = min(int(asfloat(result)),columns-1);
        else row = min(int(asfloat(result)),rows-1);
    }
    int bin = 16+2*(row*columns+column);
    int first = opticsAddress(atlas, width, bin), count = opticsAddress(atlas, width, bin+1);
    int triangles = opticsAddress(atlas, width, 4), edges = opticsAddress(atlas, width, 5);
    [loop] for (int i = 0; i < 32; i++) {
        if (i >= count) break;
        int triangle = triangles+12*opticsAddress(atlas, width, first+i);
        if (!opticsContains(atlas, width, triangle,edges,p)) continue;
        depth = asfloat(opticsInterpolate(atlas, width, triangle,p));
        return true;
    }
    depth = 0.0;
    return false;
}

public bool tryTriangleOpticalBedDepth(Texture2D<float4> atlas, float4 rectangle, float4 optics, float3 waterRelative, out float depth) {
    uint2 localBits = uint2(0u);
    [loop] for (int axis = 0; axis < 2; axis++) {
        uint left = axis == 0 ? asuint(waterRelative.x) : asuint(waterRelative.z);
        uint right = axis == 0 ? asuint(rectangle.x) : asuint(rectangle.y);
        uint result = opticsAdd(left, right ^ 0x80000000u);
        if (axis == 0) localBits.x = result;
        else localBits.y = result;
    }
    float signedDepth;
    bool hit = tryOpticsTriangle(atlas, int(optics.z), rectangle.zw, localBits, signedDepth);
    depth = max(0.0, signedDepth + waterRelative.y - optics.x);
    return hit;
}
