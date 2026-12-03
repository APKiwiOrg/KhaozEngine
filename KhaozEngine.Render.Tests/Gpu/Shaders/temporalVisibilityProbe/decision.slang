import khaoz.fullscreen;
import khaoz.temporalVisibility;

#ifdef KHAOZ_TEMPORAL_CASE_CLASSIFIER
import khaoz.temporalCaseFixture;
import khaoz.temporalParameters;
#else
struct ProbeUniforms
{
    float4 currentDepth;
    float4 sizes;
    float4 jitter;
    float4 previousJitter;
    float4 seed;
};
#endif

[[vk::binding(0, 0)]] Texture2D<float4> SceneDepth;
[[vk::binding(1, 0)]] Texture2D<float4> MotionTex;
[[vk::binding(2, 0)]] Texture2D<float4> PrevDepth;
[[vk::binding(3, 0)]] Texture2D<float4> KeyShadowVisibility;
[[vk::binding(4, 0)]] Texture2D<float4> PreviousKeyShadowVisibility;
[[vk::binding(5, 0)]] SamplerState LinearClamp;
[[vk::binding(6, 0)]] ConstantBuffer<ProbeUniforms> Probe;
[[vk::binding(7, 0)]] Texture2D<float4> CaseUvX;
[[vk::binding(8, 0)]] Texture2D<float4> CaseUvY;
[[vk::binding(9, 0)]] Texture2D<float4> CasePreviousUvX;
[[vk::binding(10, 0)]] Texture2D<float4> CasePreviousUvY;
[[vk::binding(11, 0)]] Texture2D<float4> CaseCentre;
[[vk::binding(12, 0)]] Texture2D<float4> CaseExpectedDepth;

struct Result
{
    [[vk::location(0)]] float flags : SV_Target0;
    [[vk::location(1)]] float change : SV_Target1;
};

[shader("vertex")]
FullscreenVaryings vertexMain(uint vertexId : SV_VertexID)
{
    return fullscreenTriangle(vertexId);
}

float viewDepth(int2 at)
{
    return temporalVisibilityViewDepth(MotionTex.Load(int3(at, 0)).rg, SceneDepth.Load(int3(at, 0)).r,
        Probe.currentDepth);
}

uint currentMask(TemporalVisibilitySite site)
{
    float centre = viewDepth(site.centre);
    uint accepted = 0u;
    for (int y = -1; y <= 1; y++)
        for (int x = -1; x <= 1; x++)
        {
            int2 at = clamp(site.centre + int2(x, y), int2(0), site.last);
            accepted |= temporalVisibilityCurrentBit(viewDepth(at), centre, uint((y + 1) * 3 + x + 1));
        }
    return temporalVisibilityCurrentMask(accepted, centre);
}

#ifdef KHAOZ_TEMPORAL_CASE_CLASSIFIER
static const float ClassifierDepthTolerance = 0.02;
static const float ClassifierReleaseThreshold = 0.1;

static const uint ClassPredictedFast = 1u;
static const uint ClassPredictedSlowEdge = 2u;
static const uint ClassPredictedSlowDeviation = 4u;
static const uint ClassPredictedSlowBorder = 8u;
static const uint ClassPredictedSlowBinade = 16u;
static const uint ClassPredictedRangeSkip = 32u;
static const uint ClassRangeSkipNearMarginBelow = 64u;
static const uint ClassRangeSkipNearMarginAbove = 128u;
static const uint ClassEdgeCentre = 256u;
static const uint ClassCornerCentre = 512u;
static const uint ClassNearIntegerFraction = 1024u;
static const uint ClassNaN = 2048u;
static const uint ClassPositiveInfinity = 4096u;
static const uint ClassNegativeInfinity = 8192u;
static const uint ClassBackground = 16384u;
static const uint ClassCurrentToleranceExact = 32768u;
static const uint ClassCurrentToleranceUlp = 65536u;
static const uint ClassPreviousToleranceExact = 131072u;
static const uint ClassPreviousToleranceUlp = 262144u;
static const uint ClassEmptyHistory = 524288u;
static const uint ClassFastNonFiniteNeighbour = 1048576u;
static const uint ClassFastNonFiniteStored = 2097152u;


uint classNonFinite(float v) {
    uint b = asuint(v);
    if ((b & 0x7f800000u) != 0x7f800000u) return 0u;
    if ((b & 0x007fffffu) != 0u) return ClassNaN;
    return (b & 0x80000000u) != 0u ? ClassNegativeInfinity : ClassPositiveInfinity;
}
uint classify(TemporalVisibilitySite c) {
    uint bits = 0u;
    int2 last = int2(Probe.sizes.xy) - 1;
    bool edgeX = c.centre.x == 0 || c.centre.x == last.x, edgeY = c.centre.y == 0 || c.centre.y == last.y;
    if (edgeX || edgeY) bits |= ClassEdgeCentre;
    if (edgeX && edgeY) bits |= ClassCornerCentre;
    float centreDepth = temporalVisibilityViewDepth(MotionTex.Load(int3(c.centre, 0)).rg,
        SceneDepth.Load(int3(c.centre, 0)).r, Probe.currentDepth);
    float e = c.expectedDepth;
    bits |= classNonFinite(centreDepth) | classNonFinite(e);
    bool references = classNonFinite(centreDepth) == 0u && classNonFinite(e) == 0u;
    float currentTolerance = ClassifierDepthTolerance * max(centreDepth, 1.0e-5);
    float previousTolerance = ClassifierDepthTolerance * max(e, 1.0e-5);
    float currentSum = 0.0, currentCount = 0.0, previousAccepted = 0.0;
    bool neighbourNonFinite = false, storedNonFinite = false;
    int baseX[3] = {}, baseY[3] = {}, atX[3] = {}, atY[3] = {};
    for (int y = -1; y <= 1; y++) {
        for (int x = -1; x <= 1; x++) {
            int2 at = clamp(c.centre + int2(x, y), int2(0), last);
            float2 motion = MotionTex.Load(int3(at, 0)).rg;
            if (abs(motion.x) > MotionSentinel) bits |= ClassBackground;
            float depth = temporalVisibilityViewDepth(motion, SceneDepth.Load(int3(at, 0)).r, Probe.currentDepth);
            float2 historyUv = c.previousUv + (float2(at) + 0.5 - Probe.jitter.xy) / Probe.sizes.xy - c.uv + Probe.previousJitter.xy / Probe.sizes.xy;
            float2 position = historyUv * Probe.sizes.xy - 0.5;
            int2 base = int2(floor(position));
            if (y == 0) { baseX[x + 1] = base.x; atX[x + 1] = at.x; }
            if (x == 0) { baseY[y + 1] = base.y; atY[y + 1] = at.y; }
            float2 fraction = position - float2(base);
            if (x == 0 && y == 0 && any(min(fraction, 1.0 - fraction) < float2(1.0e-3)))
                bits |= ClassNearIntegerFraction;
            if (classNonFinite(depth) != 0u) {
                bits |= classNonFinite(depth);
                if (x != 0 || y != 0) neighbourNonFinite = true;
                continue;
            }
            if (!references) continue;
            float apart = abs(depth - centreDepth);
            if (apart == currentTolerance) bits |= ClassCurrentToleranceExact;
            float up = centreDepth + currentTolerance, down = centreDepth - currentTolerance;
            if (depth == caseUlps(up, 1) || depth == caseUlps(up, -1) || depth == caseUlps(down, 1)
                || depth == caseUlps(down, -1)) bits |= ClassCurrentToleranceUlp;
            if (!(apart <= currentTolerance)) continue;
            currentSum += KeyShadowVisibility.Load(int3(at, 0)).r;
            currentCount += 1.0;
            for (int j = 0; j < 2; j++) {
                for (int i = 0; i < 2; i++) {
                    float stored = PrevDepth.Load(int3(clamp(base + int2(i, j), int2(0), last), 0)).r;
                    if (classNonFinite(stored) != 0u) {
                        bits |= classNonFinite(stored);
                        storedNonFinite = true;
                        continue;
                    }
                    if (abs(stored - e) <= previousTolerance) previousAccepted += 1.0;
                    if (abs(stored - e) == previousTolerance) bits |= ClassPreviousToleranceExact;
                    float pUp = e + previousTolerance, pDown = e - previousTolerance;
                    if (stored == caseUlps(pUp, 1) || stored == caseUlps(pUp, -1) || stored == caseUlps(pDown, 1)
                        || stored == caseUlps(pDown, -1)) bits |= ClassPreviousToleranceUlp;
                }
            }
        }
    }
    if (references && currentCount > 0.0 && previousAccepted == 0.0) bits |= ClassEmptyHistory;
    bool consecutive = baseX[0] == baseX[1] - 1 && baseX[2] == baseX[1] + 1
        && baseY[0] == baseY[1] - 1 && baseY[2] == baseY[1] + 1;
    bool inside = baseX[1] - 1 >= 0 && baseX[1] + 2 <= last.x && baseY[1] - 1 >= 0 && baseY[1] + 2 <= last.y;

    bool2 positive = bool2((asuint(Probe.jitter.x) & 0x80000000u) == 0u && asuint(Probe.jitter.x) != 0u,
        (asuint(Probe.jitter.y) & 0x80000000u) == 0u && asuint(Probe.jitter.y) != 0u);
    bool binade = false;
    for (int k = 0; k < 3; k++)
        binade = binade || (positive.x && countbits(atX[k]) == 1) || (positive.y && countbits(atY[k]) == 1);
    bool fast = !(edgeX || edgeY) && consecutive && inside && !binade;
    if (edgeX || edgeY) bits |= ClassPredictedSlowEdge;
    else if (!consecutive) bits |= ClassPredictedSlowDeviation;
    else if (!inside) bits |= ClassPredictedSlowBorder;
    else if (binade) bits |= ClassPredictedSlowBinade;
    else bits |= ClassPredictedFast;
    if (fast && references && neighbourNonFinite) bits |= ClassFastNonFiniteNeighbour;
    if (fast && references && currentCount > 0.0) {
        float lowest = 2.0, highest = -1.0;
        for (int j = -1; j <= 2; j++)
            for (int i = -1; i <= 2; i++) {
                float v = PreviousKeyShadowVisibility.Load(int3(int2(baseX[1] + i, baseY[1] + j), 0)).r;
                lowest = min(lowest, v);
                highest = max(highest, v);
            }

        float bound = max(currentSum - lowest * currentCount, highest * currentCount - currentSum);
        const float Margin = ClassifierReleaseThreshold - 1.220703125e-4;
        bool skip = bound <= Margin * currentCount;
        if (skip) bits |= ClassPredictedRangeSkip;
        if (abs(bound - Margin * currentCount) <= 4.8828125e-4 * currentCount)
            bits |= skip ? ClassRangeSkipNearMarginBelow : ClassRangeSkipNearMarginAbove;
        if (!skip && storedNonFinite) bits |= ClassFastNonFiniteStored;
    }
    return bits;
}

Result classifyOutput(TemporalVisibilitySite site)
{
    uint bits = classify(site);
    return { float(bits & 0xffffu), float(bits >> 16u) };
}
#endif

[shader("fragment")]
Result fragmentMain(FullscreenVaryings input)
{
    // Keep TEXCOORD0 before SV_Position in the FXC input.
    int3 pixel = int3(int2(input.position.xy + float2(input.uv.x * 1.0e-30, 0.0)), 0);
    int packed = int(CaseCentre.Load(pixel).r);
    TemporalVisibilitySite site;
    site.uv = float2(CaseUvX.Load(pixel).r, CaseUvY.Load(pixel).r);
    site.previousUv = float2(CasePreviousUvX.Load(pixel).r, CasePreviousUvY.Load(pixel).r);
    site.centre = int2(packed % 4096, packed / 4096);
    site.last = int2(Probe.sizes.xy) - 1;
    site.expectedDepth = CaseExpectedDepth.Load(pixel).r;
#ifdef KHAOZ_TEMPORAL_CASE_CLASSIFIER
    return classifyOutput(site);
#else
    TemporalVisibilityParameters parameters;
    parameters.size = Probe.sizes.xy;
    parameters.jitter = Probe.jitter.xy;
    parameters.previousJitter = Probe.previousJitter.xy;
    parameters.currentDepth = Probe.currentDepth;
    TemporalVisibilityRelease release = temporalVisibilityReleaseChecked(site, parameters, currentMask(site),
        MotionTex, SceneDepth, KeyShadowVisibility, PreviousKeyShadowVisibility, PrevDepth, LinearClamp);

    uint flags = release.status == TemporalVisibilityStatus.Computed ? 1u : 0u;
    if (release.released) flags |= 2u;
    if (release.path == TemporalVisibilityPath.Fast) flags |= 4u;
    else flags |= 8u;
    if (release.status == TemporalVisibilityStatus.RangeSkipped) flags |= 16u;
    if (release.path == TemporalVisibilityPath.SlowBinade) flags |= 32u;
    return { float(flags), release.signedChange };
#endif
}
