#version 450

layout(set=0,binding=0) uniform texture2D SceneDepth;
layout(set=0,binding=1) uniform texture2D MotionTex;
layout(set=0,binding=2) uniform texture2D PrevDepth;
layout(set=0,binding=3) uniform texture2D KeyShadowVisibility;
layout(set=0,binding=4) uniform texture2D PreviousKeyShadowVisibility;
layout(set=0,binding=5) uniform sampler LinearClamp;
layout(set=0,binding=6) uniform Probe { vec4 CurrentDepth; vec4 Sizes; vec4 Jitter; vec4 PreviousJitter; vec4 Seed; };
layout(set=0,binding=7) uniform texture2D CaseUvX;
layout(set=0,binding=8) uniform texture2D CaseUvY;
layout(set=0,binding=9) uniform texture2D CasePreviousUvX;
layout(set=0,binding=10) uniform texture2D CasePreviousUvY;
layout(set=0,binding=11) uniform texture2D CaseCentre;
layout(set=0,binding=12) uniform texture2D CaseExpectedDepth;

const float MotionSentinel = 60000.0;
const float BackgroundLinearDepth = 1.0e30;
// The largest finite half float. A history texel outside it is not finite, and a scene colour is held inside it before
// the luma weighting, where an infinity would become NaN.
const float HalfMax = 65504.0;
// View distance from NDC depth: perspective as OutlineMath.LinearizeDepth, orthographic linear between near and far.
// depthParams = (1 for perspective else 0, near, far, 0).
float temporalLinearDepth(float ndcDepth, vec4 depthParams) {
    return depthParams.x > 0.5
        ? (depthParams.y * depthParams.z) / (depthParams.z - ndcDepth * (depthParams.z - depthParams.y))
        : depthParams.y + ndcDepth * (depthParams.z - depthParams.y);
}
// A texel's view distance from its motion and its NDC depth. Background is read from the motion sentinel on the x
// channel alone, because the depth attachment is cleared to the background colour, not to the far plane. Both the
// resolve's and the depth store's uniforms name their depth parameters CurrentDepth.
float temporalViewDepth(vec2 motion, float ndcDepth) {
    return abs(motion.x) > MotionSentinel ? BackgroundLinearDepth : temporalLinearDepth(ndcDepth, CurrentDepth);
}

const float VisibilityReleaseThreshold = 0.1;
const float VisibilityDepthTolerance = 0.02;
const float DisocclusionTolerance = 0.02;
const float MovingSurfaceInternalPixels = 0.5;
const float MovingSurfaceMotionFraction = 0.0009765625;
const float MaxAccumulation = 15.0;
const float MovingAccumulation = 8.0;
const float MotionAccumulationPixels = 16.0;
const float GammaStill = 1.5;
const float GammaMoving = 0.75;
const float GammaMotionPixels = 3.0;
const float ReactiveGain = 4.0;
const float ReactiveStrength = 0.9;
const float LockRidgeAbsolute = 0.02;
const float LockRidgeRelative = 0.1;
const float LockMotionStartPixels = 1.0;
const float LockMotionEndPixels = 4.0;
const float LockReactiveRelease = 2.0;
const float LockDecay = 0.125;
const float LockShimmerGate = 0.5;
const float LockShimmerChangeBand = 1.0;
const float LockHoldGain = 2.0;
const float LockEdgeRelease = 1.0;
const float LockEdgeMotionFraction = 0.001953125;
const float LockEdgeFloorInternalPixels = 0.001;
const float ShadingResetExtents = 0.25;
const float ShadingChangeExtents = 0.85;
const float ShadingRingPixels = 1.5;
const float ShadingRingExtents = 0.25;
const float ShadingStrictRingExtents = 1.0;
const float ShadingLockRingShare = 0.35;
const float ShadingLockPairExtents = 0.75;
const float ShadingLockFlatShare = 0.25;
const float ShadingMaxUpscale = 1.6;
// Prior-record evidence for the colour-release veto.
const float ShadingFlickerGate = 0.25;
const float ClipFlagMinimumMove = 0.0009765625;
const float DilationReachInternalPixels = 1.25;
const float WorldMotionMetres = 0.001;
const float WorldMotionEyeFraction = 0.00390625;
const float FollowedTravelRatio = 2.0;
const float FollowedHistoryMotionFraction = 0.5;
const float FollowedStillDisplayPixels = 0.1;
const float DisocclusionVisibleShare = 0.5;
const float MovingShareConfidence = 0.0;
const float DisplayKernelConfidenceStart = 0.5;
const float DisplayKernelMotionPixels = 2.0;
const float DisplayKernelFullWeight = 0.25;
const float ChromaPrecisionFloorSteps = 4.0;
const float ShimmerFloor = 0.03125;
const float ShimmerStillPixels = 0.25;
const float ShimmerChangeBand = 3.0;
const float ShimmerClipGain = 0.35;
const float MaxStillAccumulation = 63.0;
const float VisibilityShimmerGate = 0.1;

// Integer exponent bits retain the non-finite rejection when FXC optimizes negated ordered comparisons.
bool temporalVisibilityFiniteDepth(float depth) {
    return (floatBitsToUint(depth) & 0x7f800000u) != 0x7f800000u;
}

// Current and history means have independent denominators. Reject other surfaces before interpolation,
// retaining clamped offsets and bilinear corners with their ordinary footprint multiplicity.
bool temporalVisibilityChange(vec2 uv, ivec2 centre, ivec2 last,
    vec2 previousUv, float expectedDepth, out float signedChange) {
    signedChange = 0.0;
    float centreDepth = temporalViewDepth(texelFetch(sampler2D(MotionTex, LinearClamp), centre, 0).rg,
        texelFetch(sampler2D(SceneDepth, LinearClamp), centre, 0).r);
    if (!temporalVisibilityFiniteDepth(centreDepth) || !temporalVisibilityFiniteDepth(expectedDepth)) return false;
    float currentTolerance = VisibilityDepthTolerance * max(centreDepth, 1.0e-5);
    float previousTolerance = VisibilityDepthTolerance * max(expectedDepth, 1.0e-5);
    float currentSum = 0.0;
    float currentCount = 0.0;
    float previousSum = 0.0;
    float previousWeight = 0.0;
    for (int y = -1; y <= 1; y++) {
        for (int x = -1; x <= 1; x++) {
            ivec2 at = clamp(centre + ivec2(x, y), ivec2(0), last);
            float depth = temporalViewDepth(texelFetch(sampler2D(MotionTex, LinearClamp), at, 0).rg,
                texelFetch(sampler2D(SceneDepth, LinearClamp), at, 0).r);
            if (!temporalVisibilityFiniteDepth(depth) || !(abs(depth - centreDepth) <= currentTolerance)) continue;
            currentSum += texelFetch(sampler2D(KeyShadowVisibility, LinearClamp), at, 0).r;
            currentCount += 1.0;
            // h(o) = up + (a + 0.5 - J) / S - u + Jp / S.
            vec2 historyUv = previousUv + (vec2(at) + 0.5 - Jitter.xy) / Sizes.xy
                - uv + PreviousJitter.xy / Sizes.xy;
            vec2 position = historyUv * Sizes.xy - 0.5;
            ivec2 base = ivec2(floor(position));
            vec2 fraction = position - vec2(base);
            for (int j = 0; j < 2; j++) {
                for (int i = 0; i < 2; i++) {
                    ivec2 corner = clamp(base + ivec2(i, j), ivec2(0), last);
                    float weight = (i == 0 ? 1.0 - fraction.x : fraction.x)
                        * (j == 0 ? 1.0 - fraction.y : fraction.y);
                    float storedDepth = texelFetch(sampler2D(PrevDepth, LinearClamp), corner, 0).r;
                    if (!temporalVisibilityFiniteDepth(storedDepth)
                        || !(abs(storedDepth - expectedDepth) <= previousTolerance)) continue;
                    previousSum += texelFetch(sampler2D(PreviousKeyShadowVisibility, LinearClamp), corner, 0).r * weight;
                    previousWeight += weight;
                }
            }
        }
    }
    if (!(currentCount > 0.0 && previousWeight > 0.0)) return false;
    signedChange = currentSum / currentCount - previousSum / previousWeight;
    return true;
}

struct VisibilityCase { vec2 uv; ivec2 centre; vec2 previousUv; float expectedDepth; };

VisibilityCase readCase(ivec2 f) {
    VisibilityCase c;
    c.uv = vec2(texelFetch(sampler2D(CaseUvX, LinearClamp), f, 0).r, texelFetch(sampler2D(CaseUvY, LinearClamp), f, 0).r);
    c.previousUv = vec2(texelFetch(sampler2D(CasePreviousUvX, LinearClamp), f, 0).r,
        texelFetch(sampler2D(CasePreviousUvY, LinearClamp), f, 0).r);
    int packed = int(texelFetch(sampler2D(CaseCentre, LinearClamp), f, 0).r);
    c.centre = ivec2(packed % 4096, packed / 4096);
    c.expectedDepth = texelFetch(sampler2D(CaseExpectedDepth, LinearClamp), f, 0).r;
    return c;
}

layout(location=0) out float oFlags;
layout(location=1) out float oChange;
void main() {
    VisibilityCase c = readCase(ivec2(gl_FragCoord.xy));
    float change = 0.0;
    bool valid = temporalVisibilityChange(c.uv, c.centre, ivec2(Sizes.xy) - 1, c.previousUv, c.expectedDepth, change);
    bool release = valid && abs(change) > VisibilityReleaseThreshold;
    oFlags = float((valid ? 1u : 0u) | (release ? 2u : 0u));
    oChange = change;
}
