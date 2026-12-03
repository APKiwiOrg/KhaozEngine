module "khaoz.temporalCaseFixture";

public struct ProbeUniforms
{
    public float4 currentDepth;
    public float4 sizes;
    public float4 jitter;
    public float4 previousJitter;
    public float4 seed;
};

public uint caseHash(uint v)
{
    v ^= v >> 16u;
    v *= 0x7feb352du;
    v ^= v >> 15u;
    v *= 0x846ca68bu;
    v ^= v >> 16u;
    return v;
}
uint caseNext(inout uint s) { s = caseHash(s + 0x9e3779b9u); return s; }
public float caseUnit(inout uint s) { return float(caseNext(s) >> 8u) * (1.0 / 16777216.0); }
public int caseInt(inout uint s, int n) { return int(caseNext(s) % uint(n)); }

public float caseUlps(float v, int k) {
    return v > 0.0 && v < 3.0e38 ? asfloat(uint(int(asuint(v)) + k)) : v;
}
