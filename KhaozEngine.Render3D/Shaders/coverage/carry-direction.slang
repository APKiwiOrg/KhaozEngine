bool covDirectionFinite(float v) { return (asuint(v) & 0x7f800000u) != 0x7f800000u; }
bool covDirectionFinite3(float3 v) { return covDirectionFinite(v.x) && covDirectionFinite(v.y) && covDirectionFinite(v.z); }
bool covDirectionZero(float3 v) { return v.x == 0.0 && v.y == 0.0 && v.z == 0.0; }
float3 covRecoverDirection(float3 candidate, bool valid, float3 uncovered, float3 authored, bool tangent) {
    if (valid && covDirectionFinite3(candidate)) return candidate;
    if (covDirectionFinite3(uncovered)) return uncovered;
    if (covDirectionFinite3(authored)) return authored;
    return tangent ? float3(1.0,0.0,0.0) : float3(0.0,0.0,1.0);
}
float covDirectionHandedness(float v) { return covDirectionFinite(v) ? v : 1.0; }

float3 covDirectionRead3(uint start) {
    return float3(asfloat(covWorkWord(start)),asfloat(covWorkWord(start+1u)),asfloat(covWorkWord(start+2u)));
}
void covDirectionWrite3(uint start, float3 v) {
    covStoreWork(start, asuint(v.x)); covStoreWork(start+1u, asuint(v.y)); covStoreWork(start+2u, asuint(v.z));
}
float covDirectionDot3(float3 a, float3 b) { float v = covNativeAdd(covNativeAdd(covNativeMul(a.x, b.x), covNativeMul(a.y, b.y)), covNativeMul(a.z, b.z)); return v; }
float3 covDirectionCross(float3 a, float3 b) {
    float3 v = covNativeSub(covNativeMul(a.yzx, b.zxy), covNativeMul(a.zxy, b.yzx)); return v;
}
float3 covDirectionSub(float3 a, float3 b) { return covNativeSub(a, b); }
uint covDirectionUnit(float3 v, out float3 unit) {
    unit = float3(0.0, 0.0, 0.0);
    float squared = covDirectionDot3(v,v);
    if (!covDirectionFinite3(v) || !covDirectionFinite(squared)) return 4u;
    if (!(squared > asfloat(0x00800000u))) return 8u;
    float divisor = sqrt(squared);
    unit = covNativeDiv(v, divisor);
    return covDirectionFinite3(unit) ? 0u : 4u;
}
