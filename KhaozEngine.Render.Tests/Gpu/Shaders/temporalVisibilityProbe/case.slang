import khaoz.fullscreen;
import khaoz.temporalCaseFixture;

[[vk::binding(0, 0)]] Texture2D<float4> PrevDepth;
[[vk::binding(1, 0)]] SamplerState LinearClamp;
[[vk::binding(2, 0)]] ConstantBuffer<ProbeUniforms> Probe;

struct VisibilityCase { float2 uv; int2 centre; float2 previousUv; float expectedDepth; };


int casePowerOfTwoLine(inout uint s, int last) {
    int power = int(1u << uint(caseInt(s, firstbithigh(last - 1) + 1)));
    return power + caseInt(s, 3) - 1;
}
int caseEdge(inout uint s, int last) {
    int r = caseInt(s, 5);
    return r == 0 ? 0 : r == 1 ? 1 : r == 2 ? last - 1 : r == 3 ? last : caseInt(s, last + 1);
}
VisibilityCase buildCase(int2 fragment) {
    uint s = caseHash(uint(fragment.x) * 0x8da6b343u ^ uint(fragment.y) * 0xd8163841u
        ^ (uint(Probe.seed.x) + 1u) * 0xcb1ab31fu);
    float2 size = Probe.sizes.xy;
    int2 last = int2(size) - 1;
    VisibilityCase c;
    float mode = caseUnit(s);
    bool designed = mode < 0.45;
    float2 inTexel = float2(caseUnit(s), caseUnit(s)) * 0.98 - 0.49;
    if (designed) {
        int2 tiles = int2(size) / 8;
        c.centre = int2(caseInt(s, tiles.x), caseInt(s, tiles.y)) * 8 + 3;
    } else if (mode < 0.6) {

        c.centre = int2(caseEdge(s, last.x), caseEdge(s, last.y));
        float force = caseUnit(s);
        if (force < 0.35) c.centre.x = caseUnit(s) < 0.5 ? 0 : last.x;
        else if (force < 0.7) c.centre.y = caseUnit(s) < 0.5 ? 0 : last.y;
    } else {
        c.centre = int2(caseInt(s, last.x + 1), caseInt(s, last.y + 1));
    }
    bool binadeDraw = Probe.seed.y > 0.5;
    if (binadeDraw) {

        int pick = caseInt(s, 4);
        if (pick != 1) c.centre.x = clamp(casePowerOfTwoLine(s, last.x), 1, last.x - 1);
        if (pick != 0) c.centre.y = clamp(casePowerOfTwoLine(s, last.y), 1, last.y - 1);
    }
    c.uv = (float2(c.centre) + 0.5 - Probe.jitter.xy + inTexel) / size;
    if (!designed && !binadeDraw && mode >= 0.6 && mode < 0.85) {

        float2 pixel = floor(float2(caseUnit(s), caseUnit(s)) * Probe.sizes.zw);
        c.uv = (pixel + 0.5) / Probe.sizes.zw;
        c.centre = clamp(int2(floor(c.uv * size + Probe.jitter.xy)), int2(0), last);
    }
    float motionKind = caseUnit(s);
    float2 shift = designed ? (motionKind < 0.5 ? float2(0.0) : float2(caseInt(s, 3) - 1, caseInt(s, 3) - 1))
        : motionKind < 0.6 ? float2(caseInt(s, 7) - 3, caseInt(s, 7) - 3)
        : floor((float2(caseUnit(s), caseUnit(s)) - 0.5) * 40.0);
    float2 target = float2(c.centre) + shift;
    if (mode >= 0.45 && mode < 0.6 && caseUnit(s) < 0.5)
        target = float2(caseEdge(s, last.x), caseEdge(s, last.y));
    float fractionKind = caseUnit(s);
    float2 fraction = fractionKind < 0.25 ? float2(0.0)
        : fractionKind < 0.35 ? (float2(caseUnit(s), caseUnit(s)) - 0.5) * 2.0e-3
        : float2(caseUnit(s), caseUnit(s));

    float2 offsetInTexel = c.uv * size - (float2(c.centre) + 0.5 - Probe.jitter.xy);
    c.previousUv = (target + fraction + 0.5 + offsetInTexel - Probe.previousJitter.xy) / size;
    if (fractionKind < 0.35 && caseUnit(s) < 0.6)
        c.previousUv = float2(caseUlps(c.previousUv.x, caseInt(s, 7) - 3), caseUlps(c.previousUv.y, caseInt(s, 7) - 3));
    c.previousUv = clamp(c.previousUv, float2(0.0), float2(1.0));

    int2 base = clamp(int2(floor(target + fraction)), int2(0), last);
    float corner = PrevDepth.Load(int3(base, 0)).r;
    float site = PrevDepth.Load(int3(clamp(base / 8 * 8 + 3, int2(0), last), 0)).r;
    float r = caseUnit(s);
    float e;
    if (r < 0.30) e = corner;
    else if (r < 0.45) e = site;
    else if (r < 0.60) e = caseUlps(corner, caseInt(s, 7) - 3);
    else if (r < 0.72) e = caseUlps(site / 1.02, caseInt(s, 5) - 2);
    else if (r < 0.77) e = caseUlps(site * 1.02, caseInt(s, 5) - 2);
    else if (r < 0.85) e = 0.05 * exp2(caseUnit(s) * 12.0);
    else if (r < 0.90) {
        int special = caseInt(s, 7);
        e = special == 0 ? asfloat(0x7fc00000u) : special == 1 ? asfloat(0x7f800000u)
            : special == 2 ? asfloat(0xff800000u) : special == 3 ? 0.0 : special == 4 ? -1.0
            : special == 5 ? 1.0e30 : 1.0e-6;
    } else e = PrevDepth.Load(int3(clamp(base + int2(caseInt(s, 7) - 3, caseInt(s, 7) - 3), int2(0), last), 0)).r;
    c.expectedDepth = e;
    return c;
}

struct CaseTargets
{
    float uvX : SV_Target0;
    float uvY : SV_Target1;
    float previousUvX : SV_Target2;
    float previousUvY : SV_Target3;
    float centre : SV_Target4;
    float depth : SV_Target5;
};

[shader("vertex")]
FullscreenVaryings vertexMain(uint vertexId : SV_VertexID) { return fullscreenTriangle(vertexId); }

[shader("fragment")]
CaseTargets fragmentMain(FullscreenVaryings input)
{
    // Keep TEXCOORD0 before SV_Position for FXC while the texel coordinate remains integral.
    int2 pixel = int2(input.position.xy + float2(input.uv.x * 1.0e-30, 0.0));
    VisibilityCase c = buildCase(pixel);
    return { c.uv.x, c.uv.y, c.previousUv.x, c.previousUv.y, float(c.centre.x + c.centre.y * 4096), c.expectedDepth };
}
