#version 450

layout(set=0,binding=0) uniform texture2D SceneDepth;
layout(set=0,binding=1) uniform texture2D MotionTex;
layout(set=0,binding=2) uniform texture2D PrevDepth;
layout(set=0,binding=3) uniform texture2D KeyShadowVisibility;
layout(set=0,binding=4) uniform texture2D PreviousKeyShadowVisibility;
layout(set=0,binding=5) uniform sampler LinearClamp;
layout(set=0,binding=6) uniform Probe { vec4 CurrentDepth; vec4 Sizes; vec4 Jitter; vec4 PreviousJitter; vec4 Site; };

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
const float ShimmerFloor = 0.03125;
const float ShimmerStillPixels = 0.25;
const float ShimmerChangeBand = 3.0;
const float ShimmerClipGain = 0.35;
const float MaxStillAccumulation = 63.0;
const float VisibilityShimmerGate = 0.1;

// The mask the visibility decision reads in place of this frame's 3x3 depths. Bit n is set where step n of the 3x3, in
// the visit order of temporalNeighbourTexel and of D's own loop, lies within VisibilityDepthTolerance of the centre's
// view depth, by D's finite test and D's arithmetic. VisibilityCentreFinite is set where the centre's own view depth is
// finite, and the mask is zero where it is not, since the decision returns before its 3x3 there. It is a whole number
// below 1024, which the half-float surface target holds exactly. The split's first pass stores it and the fused entry
// computes it inline, both through these two functions over the view depths their 3x3 already holds.
const uint VisibilityCentreFinite = 512u;

// Step n's bit: D's current rejection of a neighbour's view depth against the centre's.
uint temporalVisibilityCurrentBit(float depth, float centreDepth, int n) {
    float currentTolerance = VisibilityDepthTolerance * max(centreDepth, 1.0e-5);
    bool depthFinite = (floatBitsToUint(depth) & 0x7f800000u) != 0x7f800000u;
    return depthFinite && abs(depth - centreDepth) <= currentTolerance ? 1u << uint(n) : 0u;
}

// The mask from the accepted bits and the centre's view depth.
uint temporalVisibilityCurrentMask(uint accepted, float centreDepth) {
    return (floatBitsToUint(centreDepth) & 0x7f800000u) != 0x7f800000u ? accepted | VisibilityCentreFinite : 0u;
}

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

const uint VisibilityFastPath = 1u, VisibilitySlowPath = 2u, VisibilityRangeSkip = 4u, VisibilityChangeComputed = 8u;
bool temporalVisibilityReleases(vec2 uv, ivec2 centre, ivec2 last, vec2 previousUv, float expectedDepth,
    uint currentMask, out float signedChange, out uint path) {
    bool valid = temporalVisibilityChange(uv, centre, last, previousUv, expectedDepth, signedChange);
    path = VisibilitySlowPath | (valid ? VisibilityChangeComputed : 0u);
    return valid && abs(signedChange) > VisibilityReleaseThreshold;
}

layout(location=0) out vec4 Result;
void main() {
    float change = 0.0;
    uint path = 0u;
    bool release = temporalVisibilityReleases(Site.xy, ivec2(Site.zw), ivec2(Sizes.xy) - 1, Site.xy + Jitter.xy,
        Sizes.z, floatBitsToUint(Sizes.w), change, path);
    Result = vec4(change, release ? 1.0 : 0.0, float(path), 1.0);
}