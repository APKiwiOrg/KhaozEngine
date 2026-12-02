module "khaoz.temporalAccumulate";

import khaoz.temporalParameters;
import khaoz.temporalSurface;
import khaoz.temporalPrecision;
import khaoz.temporalLockRelease;
import khaoz.temporalVisibility;
#ifdef KHAOZ_TEMPORAL_FINE
import khaoz.temporalDetail;
#endif

#ifndef KHAOZ_TEMPORAL_CHECKED
#define KHAOZ_TEMPORAL_CHECKED 0
#endif

public struct TemporalHistoryInputs
{
    public TemporalSurfaceInputs surface;
    public Texture2D<float4> sceneColor;
    public Texture2D<float4> historyColor;
    public Texture2D<float4> historyConfidence;
    public SamplerState clampSampler;
#if KHAOZ_TEMPORAL_CHECKED
    public Texture2D<float4> currentVisibility;
    public Texture2D<float4> previousVisibility;
    public float4 previousJitter;
#endif
};

static const float JitterNativePhaseCount = 8.0;
static const float JitterMaxDisplayOverInternalRatio = 4.0;
static const float JitterMaxPhaseCount = 128.0;

float temporalShimmerRate(TemporalHistoryInputs inputs)
{
    float ratio = inputs.surface.resolve.Jitter.z;
    if (!(ratio > 1.0)) return 1.0 / JitterNativePhaseCount;
    ratio = min(ratio, JitterMaxDisplayOverInternalRatio);
    return 1.0 / min(JitterMaxPhaseCount, ceil(JitterNativePhaseCount * ratio * ratio));
}

float2 temporalShimmerStep(TemporalHistoryInputs inputs, float2 record, float lumaChange)
{
    float rate = temporalShimmerRate(inputs);
    return float2(lerp(record.x, lumaChange, rate), lerp(record.y, abs(lumaChange), rate));
}

float temporalShimmerScore(float drift, float swing, float lumaChange, float motionPixels, float reactive)
{
    if (!(swing >= ShimmerFloor) || !(motionPixels < ShimmerStillPixels) || !(reactive <= 0.0)
        || !(abs(lumaChange) <= ShimmerChangeBand * swing)) return 0.0;
    return clamp(1.0 - abs(drift) / max(swing, ShimmerFloor), 0.0, 1.0);
}

float temporalStillLockLoss(TemporalHistoryInputs inputs, float2 record, float lumaChange, float motionPixels, float reactive)
{
    return abs(lumaChange) <= LockShimmerChangeBand * record.y
        && temporalShimmerScore(record.x, record.y, lumaChange, motionPixels, reactive) >= LockShimmerGate
        ? temporalShimmerRate(inputs) : LockDecay;
}

bool temporalShadingFlickerVeto(float2 record, float motionPixels, float reactive)
{
    return temporalShimmerScore(record.x, record.y, 0.0, motionPixels, reactive) >= ShadingFlickerGate;
}

#if KHAOZ_TEMPORAL_CHECKED

bool temporalShimmerVisibilityChanged(TemporalHistoryInputs inputs, float2 uv, int2 centre, float2 previousUv)
{
#ifdef KHAOZ_TEMPORAL_NO_SHIMMER_GATE
    return false;
#else
    if (!(inputs.previousJitter.z > 0.5)) return false;
    float current = inputs.currentVisibility.Load(int3(centre, 0)).r;
    float2 historyUv = previousUv + (float2(centre) + 0.5 - inputs.surface.resolve.Jitter.xy) / inputs.surface.resolve.Sizes.xy - uv + inputs.previousJitter.xy / inputs.surface.resolve.Sizes.xy;
    float previous = inputs.previousVisibility.SampleLevel(inputs.clampSampler, historyUv, 0.0).r;
    return !(abs(current - previous) <= VisibilityShimmerGate);
#endif
}

#endif

public struct TemporalPixel
{
    public float3 color;
    public float confidence;
    public float stability;
    public float moved;
    public float disocclusion;
    public float reactive;
    public float clip;
    public float alpha;
    public float drift;
    public float swing;
    public float shimmer;
#ifdef KHAOZ_TEMPORAL_MOTION_PROOF
    public float4 motionProof;
#endif
#ifdef KHAOZ_TEMPORAL_PATH_PROOF
    public uint visibilityPath;
    public float visibilityChange;
#ifdef KHAOZ_TEMPORAL_FOOTPRINT_PROOF
    public uint visibilityFootprint;
#endif
#endif
};

#ifdef KHAOZ_TEMPORAL_PATH_PROOF
uint temporalVisibilityPathBits(TemporalVisibilityRelease release)
{
    uint path = 2u;
    switch (release.path)
    {
    case TemporalVisibilityPath.Fast: path = 1u; break;
    case TemporalVisibilityPath.SlowBinade: path |= 16u; break;
#ifdef KHAOZ_TEMPORAL_PATH_REASONS
    case TemporalVisibilityPath.SlowEdge: path |= 32u; break;
    case TemporalVisibilityPath.SlowDeviation: path |= 64u; break;
    case TemporalVisibilityPath.SlowBorder: path |= 128u; break;
#endif
    default: break;
    }
    if (release.status == TemporalVisibilityStatus.RangeSkipped) path |= 4u;
    if (release.status == TemporalVisibilityStatus.Computed) path |= 8u;
    return path;
}

public float4 temporalVisibilityExport(TemporalPixel p, float uvX)
{
    uint bits = asuint(p.visibilityChange);
    // Keep the full resolve live because the export uses the production bindings and writes its real state.
    float keep = any(abs(p.color) > float3(3.0e38)) || abs(p.alpha) > 3.0e38 ? 0.5 : 0.0;
    float4 exported = float4(float(p.visibilityPath) + keep, float(bits & 2047u), float((bits >> 11u) & 2047u),
        float(bits >> 22u) + uvX * 1.0e-30);
#ifdef KHAOZ_TEMPORAL_FOOTPRINT_PROOF
    if ((p.visibilityFootprint & 1u) != 0u) exported.x = -exported.x - 1.0;
    if ((p.visibilityFootprint & 2u) != 0u) exported.y = -exported.y - 1.0;
    if ((p.visibilityFootprint & 4u) != 0u) exported.z = -exported.z - 1.0;
#endif
    return exported;
}
#endif

float lanczos2(float x)
{
    float ax = abs(x);
    if (ax < 1.0e-5) return 1.0;
    if (ax >= 2.0) return 0.0;
    float px = 3.14159265 * ax;
    __target_switch
    {
    case spirv:
        // Squaring the rounded angle preserves the legacy Lanczos weight used by Vulkan history confidence.
        precise float pxSquared = px * px;
        return 2.0 * sin(px) * sin(0.5 * px) / pxSquared;
    default:
        return 2.0 * sin(px) * sin(0.5 * px) / (px * px);
    }
}

bool isRidge(float centreLuma, float a, float b, float threshold)
{
    return centreLuma - max(a, b) > threshold || min(a, b) - centreLuma > threshold;
}

public bool temporalRidge(float l0, float l1, float l2, float l3, float l4, float l5, float l6, float l7, float l8)
{
    float centreLuma = l4;
    float ridgeThreshold = max(LockRidgeAbsolute, LockRidgeRelative * centreLuma);
    return isRidge(centreLuma, l3, l5, ridgeThreshold)
        || isRidge(centreLuma, l1, l7, ridgeThreshold)
        || isRidge(centreLuma, l0, l8, ridgeThreshold)
        || isRidge(centreLuma, l2, l6, ridgeThreshold);
}

#ifdef KHAOZ_TEMPORAL_FINE
float4 sampleFineHistoryCatmullRom(Texture2D<float4> color, SamplerState sampler, float2 uv, float2 size)
#define TEMPORAL_HISTORY_COLOR color
#define TEMPORAL_HISTORY_SAMPLER sampler
#else
float4 sampleHistoryCatmullRom(TemporalHistoryInputs inputs, float2 uv, float2 size)
#define TEMPORAL_HISTORY_COLOR inputs.historyColor
#define TEMPORAL_HISTORY_SAMPLER inputs.clampSampler
#endif
{
    float2 texel = floor(mad(uv, size, float2(-0.5)));
    float2 f = mad(uv, size, -0.5 - texel);
    float2 halfF = f * 0.5;
    float2 squaredF = f * f;
    float2 scaledF = f * 1.5;
    float2 w0 = f * mad(f, 1.0 - halfF, float2(-0.5));
    float2 w2Factor = mad(f, 2.0 - scaledF, float2(0.5));
    float2 w3 = squaredF * (-0.5 + halfF);
    float2 w12 = mad(f, w2Factor, mad(squaredF, -2.5 + scaledF, float2(1.0)));
    float2 tc0 = (texel - 0.5) / size;
    float2 tc3 = (texel + 2.5) / size;
    float2 tc12 = ((texel + 0.5) + (f * w2Factor) / w12) / size;
    float4 top = TEMPORAL_HISTORY_COLOR.SampleLevel(TEMPORAL_HISTORY_SAMPLER, float2(tc12.x, tc0.y), 0.0);
    float4 left = TEMPORAL_HISTORY_COLOR.SampleLevel(TEMPORAL_HISTORY_SAMPLER, float2(tc0.x, tc12.y), 0.0);
    float4 middle = TEMPORAL_HISTORY_COLOR.SampleLevel(TEMPORAL_HISTORY_SAMPLER, tc12, 0.0);
    float4 right = TEMPORAL_HISTORY_COLOR.SampleLevel(TEMPORAL_HISTORY_SAMPLER, float2(tc3.x, tc12.y), 0.0);
    float4 bottom = TEMPORAL_HISTORY_COLOR.SampleLevel(TEMPORAL_HISTORY_SAMPLER, float2(tc12.x, tc3.y), 0.0);
    float4 sum = top * (w12.x * w0.y) + left * (w0.x * w12.y) + middle * (w12.x * w12.y) + right * (w3.x * w12.y)
        + bottom * (w12.x * w3.y);
    float weight = mad(w12.x, w3.y, mad(w3.x, w12.y,
        mad(w12.x, w12.y, mad(w12.x, w0.y, w0.x * w12.y))));
    int2 base = int2(texel);
    int2 lastTexel = int2(size) - int2(1);
    float4 t00 = TEMPORAL_HISTORY_COLOR.Load(int3(clamp(base, int2(0), lastTexel), 0));
    float4 t10 = TEMPORAL_HISTORY_COLOR.Load(int3(clamp(base + int2(1, 0), int2(0), lastTexel), 0));
    float4 t01 = TEMPORAL_HISTORY_COLOR.Load(int3(clamp(base + int2(0, 1), int2(0), lastTexel), 0));
    float4 t11 = TEMPORAL_HISTORY_COLOR.Load(int3(clamp(base + int2(1, 1), int2(0), lastTexel), 0));
    float4 texelMin = min(min(t00, t10), min(t01, t11));
    float4 texelMax = max(max(t00, t10), max(t01, t11));
    return clamp(sum / weight, texelMin, texelMax);
}
#undef TEMPORAL_HISTORY_COLOR
#undef TEMPORAL_HISTORY_SAMPLER

#ifdef KHAOZ_TEMPORAL_FINE
float4 sampleHistoryCatmullRom(TemporalHistoryInputs inputs, float2 uv, float2 size)
{
    return sampleFineHistoryCatmullRom(inputs.historyColor, inputs.clampSampler, uv, size);
}
#endif

struct DepthFootprint { float farthest; float nearest; int2 nearestTexel; float visibleShare; };

DepthFootprint temporalDepthFootprint(TemporalHistoryInputs inputs, float2 previousUv, float2 internalSize, int2 maxTexel, float expectedDepth)
{
    float2 position = mad(previousUv, internalSize, float2(-0.5));
    int2 baseTexel = int2(floor(position));
    float2 f = position - float2(baseTexel);
    DepthFootprint footprint;
    footprint.farthest = 0.0;
    footprint.nearest = 2.0 * BackgroundLinearDepth;
    footprint.nearestTexel = baseTexel;
    footprint.visibleShare = 0.0;
    for (int corner = 0; corner < 4; corner++)
    {
        int2 texel = clamp(baseTexel + int2(corner & 1, corner >> 1), int2(0), maxTexel);
        float stored = inputs.surface.previousDepth.Load(int3(texel, 0)).r;
        footprint.farthest = max(footprint.farthest, stored);
        if (stored < footprint.nearest)
        {
            footprint.nearest = stored;
            footprint.nearestTexel = texel;
        }
        float weight = lerp(1.0 - f.x, f.x, float(corner & 1)) * lerp(1.0 - f.y, f.y, float(corner >> 1));
        if (!(stored < expectedDepth * (1.0 - DisocclusionTolerance))) footprint.visibleShare += weight;
    }
    return footprint;
}

public float temporalStoreLock(float lockValue, float moved)
{
    return moved > 2.5 ? -5.0 - lockValue : moved > 1.5 ? -3.0 - lockValue : moved > 0.5 ? -1.0 - lockValue
        : lockValue;
}
bool temporalStoredMoved(float stored) { return stored < -0.5; }
bool temporalStoredBand(float stored) { return stored < -2.5; }
bool temporalStoredFollowed(float stored) { return stored < -4.5; }

float temporalStoredLock(float stored)
{
    return temporalStoredMoved(stored) ? fmod(-1.0 - stored, 2.0) : stored;
}

public int2 temporalDisplaySize(TemporalHistoryInputs inputs) { return int2(inputs.surface.resolve.Sizes.zw); }

public void temporalPixelSite(TemporalHistoryInputs inputs, int2 displayPixel, out float2 uv, out int2 maxTexel,
    out int2 centreTexel)
{
    float2 internalSize = inputs.surface.resolve.Sizes.xy;
    uv = (float2(displayPixel) + 0.5) / inputs.surface.resolve.Sizes.zw;
    maxTexel = int2(internalSize) - int2(1);
    centreTexel = clamp(int2(floor(mad(uv, internalSize, inputs.surface.resolve.Jitter.xy))), int2(0), maxTexel);
}

public struct TemporalKernels {
    public TemporalAccumulationVector x;
    public TemporalAccumulationVector y;
    public TemporalAccumulationVector displayX;
    public TemporalAccumulationVector displayY;
};

public TemporalKernels temporalKernels(TemporalHistoryInputs inputs, float2 uv, int2 centreTexel, int2 maxTexel)
{
    float2 jitter = inputs.surface.resolve.Jitter.xy;
    float2 internalSize = inputs.surface.resolve.Sizes.xy;
    float displayOverInternal = inputs.surface.resolve.Jitter.z;
    TemporalKernels kernels;
    kernels.x = TemporalAccumulationVector(0.0);
    kernels.y = TemporalAccumulationVector(0.0);
    kernels.displayX = TemporalAccumulationVector(0.0);
    kernels.displayY = TemporalAccumulationVector(0.0);
    for (int i = 0; i < 3; i++)
    {
        int2 texel = clamp(centreTexel + int2(i - 1), int2(0), maxTexel);
        // The contracted pixel distance preserves the half weights at rounding boundaries on Metal.
        float2 toSample = mad(-uv, internalSize, (float2(texel) + 0.5) - jitter);
        kernels.x[i] = TemporalAccumulationScalar(lanczos2(toSample.x));
        kernels.y[i] = TemporalAccumulationScalar(lanczos2(toSample.y));
        kernels.displayX[i] = TemporalAccumulationScalar(lanczos2(toSample.x * displayOverInternal));
        kernels.displayY[i] = TemporalAccumulationScalar(lanczos2(toSample.y * displayOverInternal));
    }
    return kernels;
}

TemporalAccumulationScalar temporalLanczosWeight(TemporalKernels kernels, int x, int y) { return kernels.x[x] * kernels.y[y]; }

public struct TemporalNeighbourhood
{
    public float3 momentSum;
    public float3 momentSquares;
    public TemporalAccumulationVector neighbourMin;
    public TemporalAccumulationVector neighbourMax;
    public TemporalAccumulationScalar alphaMin;
    public TemporalAccumulationScalar alphaMax;
    public float4 reconstruction;
    public float reconstructionWeight;
    public float4 display;
    public TemporalAccumulationScalar sampleWeight;
    public TemporalAccumulationScalar reactiveDifference;
    public float centreLuma;
};

public TemporalNeighbourhood temporalNeighbourhood()
{
    TemporalNeighbourhood n;
    n.momentSum = float3(0.0);
    n.momentSquares = float3(0.0);
    n.neighbourMin = TemporalAccumulationVector(TemporalRangeLimit);
    n.neighbourMax = TemporalAccumulationVector(-TemporalRangeLimit);
    n.alphaMin = TemporalAccumulationScalar(TemporalRangeLimit);
    n.alphaMax = TemporalAccumulationScalar(-TemporalRangeLimit);
    n.reconstruction = float4(0.0);
    n.reconstructionWeight = 0.0;
    n.display = float4(0.0);
    n.sampleWeight = TemporalAccumulationScalar(0.0);
    n.reactiveDifference = TemporalAccumulationScalar(0.0);
    n.centreLuma = 0.0;
    return n;
}

public void temporalGather(inout TemporalNeighbourhood n, TemporalKernels kernels, int x, int y, TemporalAccumulationVector ycc, TemporalAccumulationScalar alpha,
    TemporalAccumulationScalar reactiveDifference)
    {
    n.momentSum += float3(ycc);
    n.momentSquares = mad(float3(ycc), float3(ycc), n.momentSquares);
    n.neighbourMin = min(n.neighbourMin, ycc);
    n.neighbourMax = max(n.neighbourMax, ycc);
    n.alphaMin = min(n.alphaMin, alpha);
    n.alphaMax = max(n.alphaMax, alpha);
    float lanczosWeight = float(temporalLanczosWeight(kernels, x, y));
    n.reconstruction += float4(float3(ycc), float(alpha)) * lanczosWeight;
    n.reconstructionWeight += lanczosWeight;
    TemporalAccumulationScalar displayWeight = kernels.displayX[x] * kernels.displayY[y];
#ifndef KHAOZ_TEMPORAL_DISPLAY_SIZE
    n.display += float4(float3(ycc), 1.0) * float(displayWeight);
#endif
    n.sampleWeight = max(n.sampleWeight, clamp(displayWeight, TemporalAccumulationScalar(0.0), TemporalAccumulationScalar(1.0)));
    n.reactiveDifference = max(n.reactiveDifference, reactiveDifference);
    if (x == 1 && y == 1) n.centreLuma = float(ycc.x);
}

float temporalDisplayShare(TemporalHistoryInputs inputs, bool useHistory, float confidence, float motionPixels, float reactive)
{
    if (!useHistory || !(inputs.surface.resolve.Jitter.z > 1.0)) return 0.0;
    float converged = clamp((confidence - DisplayKernelConfidenceStart) / (1.0 - DisplayKernelConfidenceStart),
        0.0, 1.0);
    float still = 1.0 - clamp(motionPixels / DisplayKernelMotionPixels, 0.0, 1.0);
    return converged * still * (1.0 - reactive);
}

float3 temporalDisplayCurrent(float3 current, float4 display, float share, float3 neighbourMin, float3 neighbourMax)
{
    share *= clamp(display.w / DisplayKernelFullWeight, 0.0, 1.0);
    return lerp(current, clamp(display.xyz / max(display.w, 1.0e-4), neighbourMin, neighbourMax), share);
}

float2 temporalPreviousUv(TemporalHistoryInputs inputs, float2 uv, float2 motion, bool isBackground)
{
    float2 previousUv = float2(-1.0);
    if (isBackground)
    {
        float2 ndcXY = temporalUvToNdc(uv);
        float4 previousClip = mul(inputs.surface.resolve.BackgroundToPrevious, float4(ndcXY, 1.0, 1.0));
        if (previousClip.w > 1.0e-6)
            previousUv = temporalClipToUv(previousClip);
    } else
    {
        previousUv = uv - motion;
    }
    return previousUv;
}

float2 temporalHistoryRingShift(TemporalHistoryInputs inputs, float2 previousUv, float2 displaySize, float aroundLuma, float side)
{
    float2 reach = float2(ShadingRingPixels) / displaySize;
    float ring = 0.0;
    float2 opposite = float2(0.0);
    for (int corner = 0; corner < 4; corner++)
    {
        float2 offset = reach * float2((corner & 1) == 0 ? -1.0 : 1.0, (corner >> 1) == 0 ? -1.0 : 1.0);
        float3 tap = inputs.historyColor.SampleLevel(inputs.clampSampler, previousUv + offset, 0.0).rgb;
        float luma = rgbToYCoCg(temporalWeighted(tap)).x;
        ring += luma;
        opposite[(corner == 0 || corner == 3) ? 0 : 1] += luma;
    }
    float2 shift = (0.5 * opposite - float2(aroundLuma)) * sign(side);
    return float2((0.25 * ring - aroundLuma) * sign(side), min(shift.x, shift.y));
}

#ifdef KHAOZ_TEMPORAL_FINE
public float4 detailMeanAt(Texture2D<float4> color, SamplerState sampler, float2 uv, float2 size,
    inout TemporalFinePixel pixel)
{
    pixel.a = sampleFineHistoryCatmullRom(color, sampler, uv + float2(-0.25, -0.25) / size, size * 2.0);
    pixel.b = sampleFineHistoryCatmullRom(color, sampler, uv + float2(0.25, -0.25) / size, size * 2.0);
    pixel.c = sampleFineHistoryCatmullRom(color, sampler, uv + float2(-0.25, 0.25) / size, size * 2.0);
    pixel.d = sampleFineHistoryCatmullRom(color, sampler, uv + float2(0.25, 0.25) / size, size * 2.0);
    return ((pixel.a + pixel.b) + (pixel.c + pixel.d)) * 0.25;
}

bool detailFiniteHistory(float2 state, float2 record)
{
    return all(state > float2(-HalfMax)) && all(state < float2(HalfMax))
        && all(record > float2(-HalfMax)) && all(record < float2(HalfMax));
}

bool detailFiniteColour(float4 fetched)
{
    return all(fetched > float4(-HalfMax)) && all(fetched < float4(HalfMax));
}

struct TemporalFineLock { float value; bool carried; bool visibility; };

TemporalFineLock detailEvaluateLock(TemporalHistoryInputs inputs, float2 historyState, float2 historyRecord,
    float lumaChange, float motionPixels, float reactive, bool useHistory, bool heldFromFarther,
    bool ridge, bool ownReprojected, float edgeMotion, float2 uv, int2 centreTexel, int2 maxTexel,
    float2 previousUv, float expectedDepth, TemporalSurface surface)
{
    float2 internalSize = inputs.surface.resolve.Sizes.xy;
    float2 jitter = inputs.surface.resolve.Jitter.xy;
    float lockLoss = temporalStillLockLoss(inputs, historyRecord, lumaChange, motionPixels, reactive);
#if KHAOZ_TEMPORAL_CHECKED
    if (lockLoss != LockDecay && temporalShimmerVisibilityChanged(inputs, uv, centreTexel, previousUv)) lockLoss = LockDecay;
#endif
    float lockValue = useHistory && !heldFromFarther ? max(historyState.y - lockLoss, 0.0) : 0.0;
    if (ridge) lockValue = 1.0;
    float releaseEdgeMotion = ownReprojected && useHistory ? 0.0 : edgeMotion;

    [branch] if (asuint(lockValue) != 0u
        || (asuint(motionPixels) & 0x7f800000u) == 0x7f800000u
        || (asuint(reactive) & 0x7f800000u) == 0x7f800000u
        || (asuint(releaseEdgeMotion) & 0x7f800000u) == 0x7f800000u)
    {
        lockValue = temporalReleaseLock(lockValue, motionPixels, reactive, releaseEdgeMotion, inputs.surface.resolve.Sizes.x);
    }

    bool carriedLock = !ridge && lockValue > 0.0;

    bool visibilityReleased = false;
#if KHAOZ_TEMPORAL_CHECKED
    if (asuint(lockValue) != 0u && useHistory && !surface.background && inputs.previousJitter.z > 0.5)
    {
        TemporalVisibilitySite site = { uv, centreTexel, maxTexel, previousUv, expectedDepth };
        TemporalVisibilityParameters visibility = { internalSize, jitter, inputs.previousJitter.xy,
            inputs.surface.resolve.CurrentDepth };
        visibilityReleased = temporalVisibilityReleaseChecked(site, visibility, surface.visibilityMask,
            inputs.surface.motion, inputs.surface.sceneDepth, inputs.currentVisibility, inputs.previousVisibility,
            inputs.surface.previousDepth, inputs.clampSampler).released;
        if (visibilityReleased) lockValue = 0.0;
    }
#endif
    return { lockValue, carriedLock, visibilityReleased };
}

bool detailCandidateLocked(TemporalHistoryInputs inputs, float4 fetched, float2 state, float2 record,
    float4 current, float motionPixels, float reactive, bool historyAccepted, bool heldFromFarther,
    bool ridge, bool ownReprojected, float edgeMotion, float2 uv, int2 centreTexel, int2 maxTexel,
    float2 previousUv, float expectedDepth, TemporalSurface surface)
{
    bool useHistory = historyAccepted && detailFiniteColour(fetched) && detailFiniteHistory(state, record);
    float4 history = useHistory ? max(fetched, float4(0.0)) : float4(0.0);
    float2 historyState = useHistory ? clamp(state, float2(0.0),
        float2(MaxStillAccumulation / MaxAccumulation, 1.0)) : float2(0.0);
    float2 historyRecord = useHistory ? record : float2(0.0);
    float lumaChange = current.x - rgbToYCoCg(toWeighted(history.rgb)).x;
    return detailEvaluateLock(inputs, historyState, historyRecord, lumaChange, motionPixels, reactive, useHistory,
        heldFromFarther, ridge, ownReprojected, edgeMotion, uv, centreTexel, maxTexel, previousUv,
        expectedDepth, surface).value > 0.0;
}
#endif

public TemporalPixel temporalAccumulatePixel(TemporalHistoryInputs inputs, float2 uv, int2 centreTexel, int2 maxTexel, TemporalNeighbourhood n,
    TemporalKernels kernels, bool ridge, TemporalSurface surface
#ifdef KHAOZ_TEMPORAL_FINE
    , TemporalFineHistory fine, int2 displayPixel, out TemporalFinePixel detail
#endif
    )
{
#ifdef KHAOZ_TEMPORAL_FINE
    detail = {};
#endif
    float2 internalSize = inputs.surface.resolve.Sizes.xy;
    float2 displaySize = inputs.surface.resolve.Sizes.zw;
    float2 jitter = inputs.surface.resolve.Jitter.xy;
    bool historyValid = inputs.surface.resolve.Jitter.w > 0.5;
    float3 neighbourMin = float3(n.neighbourMin);
    float3 neighbourMax = float3(n.neighbourMax);
    float alphaMin = float(n.alphaMin);
    float alphaMax = float(n.alphaMax);
    float reconstructionWeight = n.reconstructionWeight;
    float sampleWeight = float(n.sampleWeight);

    float reactive = clamp(float(n.reactiveDifference) * ReactiveGain, 0.0, 1.0);
    const float neighbourhoodShare = 1.0 / 9.0;
    float3 mean = n.momentSum * neighbourhoodShare;
    float3 deviation = sqrt(max(mad(n.momentSquares, float3(neighbourhoodShare), -(mean * mean)), float3(0.0)));
    float4 current = n.reconstruction / max(reconstructionWeight, 1.0e-4);

    current.xyz = clamp(current.xyz, neighbourMin, neighbourMax);
    current.w = clamp(current.w, alphaMin, alphaMax);

    float expectedDepth = surface.expectedDepth;
    bool depthTested = surface.depthTested;
    bool nearerMoved = surface.nearerMoved;
    bool band = surface.band;
    bool followed = surface.followed;
    bool ownReprojected = surface.ownReprojected;
    bool narrowMoving = surface.narrowMoving;
    bool movingEdge = surface.movingEdge;
    float edgeMotion = surface.edgeMotion;
    float2 previousUv = temporalPreviousUv(inputs, uv, surface.motion, surface.background);
    bool onScreen = all((previousUv >= float2(0.0))) && all((previousUv <= float2(1.0)));
    float motionPixels = onScreen ? length((uv - previousUv) * displaySize) : 0.0;

    float2 fetchedState = float2(0.0);
    float2 fetchedRecord = float2(0.0);
    bool carriedMoved = false;
    bool carriedBand = false;
    bool carriedFollowed = false;
    if (historyValid && onScreen)
    {
        float2 statePosition = mad(previousUv, displaySize, float2(-0.5));
        int2 stateBase = int2(floor(statePosition));
        float2 stateFraction = statePosition - float2(stateBase);
        int2 lastState = int2(displaySize) - int2(1);
        float4 s00 = inputs.historyConfidence.Load(int3(clamp(stateBase, int2(0), lastState), 0));
        float4 s10 = inputs.historyConfidence.Load(int3(clamp(stateBase + int2(1, 0), int2(0), lastState), 0));
        float4 s01 = inputs.historyConfidence.Load(int3(clamp(stateBase + int2(0, 1), int2(0), lastState), 0));
        float4 s11 = inputs.historyConfidence.Load(int3(clamp(stateBase + int2(1, 1), int2(0), lastState), 0));
        float2 g = 1.0 - stateFraction;
        float4 bilinear = float4(g.x * g.y, stateFraction.x * g.y, g.x * stateFraction.y,
            stateFraction.x * stateFraction.y);
        float4 carried = step(float4(1.0e-3), bilinear);

        float carriedLeast = min(min(carried.x > 0.5 ? s00.y : 0.0, carried.y > 0.5 ? s10.y : 0.0),
            min(carried.z > 0.5 ? s01.y : 0.0, carried.w > 0.5 ? s11.y : 0.0));
        carriedMoved = temporalStoredMoved(carriedLeast);
        carriedBand = temporalStoredBand(carriedLeast);
        carriedFollowed = temporalStoredFollowed(carriedLeast);
        s00.y = temporalStoredLock(s00.y);
        s10.y = temporalStoredLock(s10.y);
        s01.y = temporalStoredLock(s01.y);
        s11.y = temporalStoredLock(s11.y);
        fetchedState = float2(dot(bilinear, float4(s00.x, s10.x, s01.x, s11.x)),
            max(max(carried.x * s00.y, carried.y * s10.y), max(carried.z * s01.y, carried.w * s11.y)));
        fetchedRecord = float2(dot(bilinear, float4(s00.z, s10.z, s01.z, s11.z)),
            dot(bilinear, float4(s00.w, s10.w, s01.w, s11.w)));
    }

    bool followedElsewhere = !carriedFollowed;
    if (carriedFollowed && !nearerMoved && motionPixels > FollowedStillDisplayPixels)
    {
        float2 ownMotion = (uv - previousUv) * internalSize;
        int2 historyTexel = int2(floor(previousUv * internalSize + jitter));
        float apart = 0.0;
        for (int y = -1; y <= 1; y++)
        {
            for (int x = -1; x <= 1; x++)
            {
                float2 shown = inputs.surface.motion.Load(int3(temporalNeighbourTexel(historyTexel, x, y, maxTexel), 0)).rg;
                if (!(abs(shown.x) > MotionSentinel)) apart = max(apart, length(shown * internalSize - ownMotion));
            }
        }
        followedElsewhere = apart > FollowedHistoryMotionFraction * length(ownMotion);
    }

    bool disoccluded = false;
    bool heldFromFarther = false;
    if (historyValid && onScreen && (depthTested || movingEdge))
    {
        DepthFootprint footprint = temporalDepthFootprint(inputs, previousUv, internalSize, maxTexel, expectedDepth);
        disoccluded = depthTested && (!(expectedDepth > 1.0e-6)
            || footprint.farthest < expectedDepth * (1.0 - DisocclusionTolerance)
            || (carriedBand && !nearerMoved && !(expectedDepth < footprint.nearest * (1.0 - DisocclusionTolerance))
                && followedElsewhere)
            || (carriedMoved ? footprint.visibleShare < 1.0 - 1.0e-3
                : footprint.visibleShare < DisocclusionVisibleShare
                    && fetchedState.y <= 1.0 - 0.5 * LockDecay
                    && !temporalNarrowDepth(inputs.surface, footprint.nearestTexel, footprint.nearest, maxTexel, false)));
        heldFromFarther = movingEdge && expectedDepth < footprint.nearest * (1.0 - DisocclusionTolerance);
    }

    bool useHistory = historyValid && onScreen && !disoccluded;
#ifdef KHAOZ_TEMPORAL_FINE_VALIDITY
    useHistory = useHistory && detailFiniteHistory(fetchedState, fetchedRecord);
    [branch] if (useHistory)
    {
        float4 sampled = detailStill(motionPixels) ? sampleHistoryCatmullRom(inputs, previousUv, displaySize)
            : detailMeanAt(fine.color, inputs.clampSampler, previousUv, displaySize, detail);
        useHistory = detailFiniteColour(sampled);
    }
    detail.classification = float4(previousUv, motionPixels, useHistory ? 0.0 : 1.0);
    return {};
#else
    float4 history = float4(0.0);
    float2 historyState = float2(0.0);
    float2 historyRecord = float2(0.0);
    if (useHistory)
    {
#ifdef KHAOZ_TEMPORAL_FINE
#if defined(KHAOZ_TEMPORAL_FINE_CLASSIFY) || defined(KHAOZ_TEMPORAL_FINE_CLASSIFY_EXPORT)
        float4 fetched = detailStill(motionPixels) ? sampleHistoryCatmullRom(inputs, previousUv, displaySize)
            : detailMeanAt(fine.color, inputs.clampSampler, previousUv, displaySize, detail);
#else
        bool useDetail = detailGate(fine, displayPixel, displaySize, motionPixels);
        if (useDetail)
        {
            detail.mean = detailMeanAt(fine.color, inputs.clampSampler, previousUv, displaySize, detail);
            if (detailCheckCandidateLock(motionPixels))
                useDetail = !detailCandidateLocked(inputs, detail.mean, fetchedState, fetchedRecord, current, motionPixels,
                    reactive, useHistory, heldFromFarther, ridge, ownReprojected, edgeMotion, uv, centreTexel,
                    maxTexel, previousUv, expectedDepth, surface);
        }
        float4 fetched;
        if (useDetail)
        {
            fetched = detail.mean;
            detail.transport = float4(previousUv, 0.0, 1.0);
        } else
        {
            detail.mean = float4(0.0);
            fetched = sampleHistoryCatmullRom(inputs, previousUv, displaySize);
        }
#endif
#else
        float4 fetched = sampleHistoryCatmullRom(inputs, previousUv, displaySize);
#endif
        bool finite = all((fetched > float4(-HalfMax))) && all((fetched < float4(HalfMax)))
            && all((fetchedState > float2(-HalfMax))) && all((fetchedState < float2(HalfMax)))
            && all((fetchedRecord > float2(-HalfMax))) && all((fetchedRecord < float2(HalfMax)));
        if (finite)
        {
            history = max(fetched, float4(0.0));
            historyState = clamp(fetchedState, float2(0.0), float2(MaxStillAccumulation / MaxAccumulation, 1.0));
            historyRecord = fetchedRecord;
        } else
        {
            useHistory = false;
        }
    }

    float3 historyYcc = rgbToYCoCg(toWeighted(history.rgb));
    float lumaChange = current.x - historyYcc.x;

    float motionCap = lerp(MaxAccumulation, MovingAccumulation,
        clamp(motionPixels / MotionAccumulationPixels, 0.0, 1.0));

#ifdef KHAOZ_TEMPORAL_FINE
    TemporalFineLock lock = detailEvaluateLock(inputs, historyState, historyRecord, lumaChange, motionPixels,
        reactive, useHistory, heldFromFarther, ridge, ownReprojected, edgeMotion, uv, centreTexel, maxTexel,
        previousUv, expectedDepth, surface);
    float lockValue = lock.value;
    bool carriedLock = lock.carried;
    bool visibilityReleased = lock.visibility;
#else
    float lockLoss = temporalStillLockLoss(inputs, historyRecord, lumaChange, motionPixels, reactive);
#if KHAOZ_TEMPORAL_CHECKED
    if (lockLoss != LockDecay && temporalShimmerVisibilityChanged(inputs, uv, centreTexel, previousUv)) lockLoss = LockDecay;
#endif
    float lockValue = useHistory && !heldFromFarther ? max(historyState.y - lockLoss, 0.0) : 0.0;
    if (ridge) lockValue = 1.0;
    float releaseEdgeMotion = ownReprojected && useHistory ? 0.0 : edgeMotion;

    [branch] if (asuint(lockValue) != 0u
        || (asuint(motionPixels) & 0x7f800000u) == 0x7f800000u
        || (asuint(reactive) & 0x7f800000u) == 0x7f800000u
        || (asuint(releaseEdgeMotion) & 0x7f800000u) == 0x7f800000u)
        {
        lockValue = temporalReleaseLock(lockValue, motionPixels, reactive, releaseEdgeMotion, inputs.surface.resolve.Sizes.x);
    }

    bool carriedLock = !ridge && lockValue > 0.0;

    bool visibilityReleased = false;
#ifdef KHAOZ_TEMPORAL_PATH_PROOF
    uint visibilityPath = 256u | (asuint(lockValue) == 0u ? 512u : 0u);
    float visibilityChange = 0.0;
#ifdef KHAOZ_TEMPORAL_FOOTPRINT_PROOF
    uint visibilityFootprint = 0u;
#endif
#endif
#if KHAOZ_TEMPORAL_CHECKED
    if (asuint(lockValue) != 0u && useHistory && !surface.background && inputs.previousJitter.z > 0.5)
    {
        TemporalVisibilitySite site = { uv, centreTexel, maxTexel, previousUv, expectedDepth };
        TemporalVisibilityParameters visibility = { internalSize, jitter, inputs.previousJitter.xy,
            inputs.surface.resolve.CurrentDepth };
#ifdef KHAOZ_TEMPORAL_PATH_PROOF
        TemporalVisibilityRelease observed = temporalVisibilityReleaseChecked(site, visibility, surface.visibilityMask,
            inputs.surface.motion, inputs.surface.sceneDepth, inputs.currentVisibility, inputs.previousVisibility,
            inputs.surface.previousDepth, inputs.clampSampler);
        visibilityReleased = observed.released;
        visibilityPath |= temporalVisibilityPathBits(observed);
        visibilityChange = observed.signedChange;
#ifdef KHAOZ_TEMPORAL_FOOTPRINT_PROOF
        visibilityFootprint = temporalVisibilityFootprint(site, visibility, observed.path, inputs.surface.motion,
            inputs.surface.sceneDepth, inputs.currentVisibility, inputs.previousVisibility, inputs.surface.previousDepth);
#endif
#else
        visibilityReleased = temporalVisibilityReleaseChecked(site, visibility, surface.visibilityMask,
            inputs.surface.motion, inputs.surface.sceneDepth, inputs.currentVisibility, inputs.previousVisibility,
            inputs.surface.previousDepth, inputs.clampSampler).released;
#endif
        if (visibilityReleased) lockValue = 0.0;
    }
#endif
#endif
    float hold = clamp(lockValue * LockHoldGain, 0.0, 1.0);

    float gamma = lerp(GammaStill, GammaMoving, clamp(motionPixels / GammaMotionPixels, 0.0, 1.0));
    float3 clipRadius = gamma * deviation;
    // Fuse the variance bounds from the sum on Metal to preserve the stored Quality history color.
    float3 boxMin = mad(n.momentSum, float3(neighbourhoodShare), -clipRadius);
    float3 boxMax = mad(n.momentSum, float3(neighbourhoodShare), clipRadius);
    float3 boxCentre = 0.5 * (boxMin + boxMax);
    float3 boxExtent = 0.5 * (boxMax - boxMin) + float3(1.0e-5);
    float3 fromCentre = historyYcc - boxCentre;

    float ridgeStep = max(LockRidgeAbsolute, LockRidgeRelative * mean.x);
    float releaseExtent = max(boxExtent.x, ridgeStep);
    bool released = false;
    bool upscaled = inputs.surface.resolve.Jitter.z > 1.0;
    bool strict = carriedLock || !(motionPixels < LockMotionStartPixels);
    if (useHistory && inputs.surface.resolve.Jitter.z < ShadingMaxUpscale
        && (ridge || boxExtent.x > (carriedLock ? ShadingLockFlatShare : 1.0) * ridgeStep)
        && abs(fromCentre.x) > (1.0 + ShadingResetExtents) * releaseExtent)
        {
        float ownShift = abs(historyYcc.x - current.x);
        bool ownChanged = ownShift > ShadingChangeExtents * inputs.surface.resolve.Jitter.z * releaseExtent;
        released = ownChanged && !upscaled && !strict;
        if (!released && (ownChanged || !upscaled))
        {
            float2 ringShift = temporalHistoryRingShift(inputs, previousUv, displaySize,
                (n.momentSum.x - n.centreLuma) / 8.0, fromCentre.x);
            released = ringShift.x > (strict ? max(ShadingStrictRingExtents * releaseExtent,
                carriedLock ? ShadingLockRingShare * ownShift : 0.0) : ShadingRingExtents * releaseExtent)
                && (!carriedLock || ringShift.y > ShadingLockPairExtents * releaseExtent);
        }
    }
    bool shadingFlickerVeto = released && temporalShadingFlickerVeto(historyRecord, motionPixels, reactive);
#if KHAOZ_TEMPORAL_CHECKED
    shadingFlickerVeto = shadingFlickerVeto && !visibilityReleased
        && !temporalShimmerVisibilityChanged(inputs, uv, centreTexel, previousUv);
#endif
    if (shadingFlickerVeto) released = false;
    if (released || visibilityReleased) hold = 0.0;

    float2 shimmerRecord = useHistory ? temporalShimmerStep(inputs, historyRecord, lumaChange) : float2(0.0);

    float shimmer = released ? 0.0 : temporalShimmerScore(shimmerRecord.x, shimmerRecord.y, lumaChange, motionPixels, reactive);
#if KHAOZ_TEMPORAL_CHECKED

    if (shimmer > 0.0 && (visibilityReleased || temporalShimmerVisibilityChanged(inputs, uv, centreTexel, previousUv)))
        shimmer = 0.0;
#endif

    float cap = lerp(motionCap, MaxStillAccumulation, shimmer);
    float accumulated = useHistory && !released
        ? min(historyState.x * MaxAccumulation, cap) * (1.0 - reactive * ReactiveStrength)
        : 0.0;

    float shimmerReach = ShimmerClipGain * shimmer * shimmerRecord.y;
    float3 clipMin = float3(boxMin.x - shimmerReach, boxMin.yz);
    float3 clipMax = float3(boxMax.x + shimmerReach, boxMax.yz);
    float3 clipCentre = 0.5 * (clipMin + clipMax);
    float3 clipExtent = 0.5 * (clipMax - clipMin) + float3(1.0e-5);

    if (motionPixels < ShimmerStillPixels)
    {

        float largestHistory = max(history.r, max(history.g, history.b));
        float halfStep = max(asfloat(asuint(largestHistory) & 0x7f800000u) / 1024.0,
            0.000000059604644775390625);

        float weightedStep = halfStep / max(1.0 + temporalLuma(history.rgb) - halfStep, 1.0e-4);
        float2 chromaFloor = ChromaPrecisionFloorSteps * weightedStep * (float2(1.0) + abs(historyYcc.yz));
        clipExtent.yz = max(clipExtent.yz, chromaFloor);
    }
    float3 clipFrom = historyYcc - clipCentre;
    float3 clipExcess = abs(clipFrom) / clipExtent;
    clipExcess.x *= 1.0 - hold;
    float clipScale = max(clipExcess.x, max(clipExcess.y, clipExcess.z));
    float3 clipped = clipScale > 1.0 ? clipCentre + clipFrom / clipScale : historyYcc;
    clipped.x = lerp(clipped.x, historyYcc.x, hold);
    float historyAlpha = clamp(history.a, alphaMin, alphaMax);

    float movingShare = 0.0;
    if (narrowMoving)
    {
        float ownDepth = temporalViewDepth(inputs.surface.motion.Load(int3(centreTexel, 0)).rg, inputs.surface.sceneDepth.Load(int3(centreTexel, 0)).r, inputs.surface.resolve.CurrentDepth);
        float4 nearerSum = float4(0.0);
        float nearerWeight = 0.0;
        for (int y = -1; y <= 1; y++)
        {
            for (int x = -1; x <= 1; x++)
            {
                int2 texel = temporalNeighbourTexel(centreTexel, x, y, maxTexel);
                float4 sceneColor = inputs.sceneColor.Load(int3(texel, 0));
                float3 ycc = rgbToYCoCg(temporalWeighted(sceneColor.rgb));
                float lanczosWeight = float(temporalLanczosWeight(kernels, x + 1, y + 1));
                float viewDepth = temporalViewDepth(inputs.surface.motion.Load(int3(texel, 0)).rg, inputs.surface.sceneDepth.Load(int3(texel, 0)).r, inputs.surface.resolve.CurrentDepth);
                if (ownDepth > viewDepth * (1.0 + DisocclusionTolerance))
                {
                    nearerSum += float4(ycc, sceneColor.a) * lanczosWeight;
                    nearerWeight += lanczosWeight;
                }
            }
        }
        if (nearerWeight > 1.0e-4)
        {
            movingShare = clamp(nearerWeight / max(reconstructionWeight, 1.0e-4), 0.0, 1.0) * (1.0 - hold);
            float4 movingColor = nearerSum / nearerWeight;
            clipped = lerp(clipped, clamp(movingColor.xyz, neighbourMin, neighbourMax), movingShare);
            historyAlpha = lerp(historyAlpha, clamp(movingColor.w, alphaMin, alphaMax), movingShare);
        }
    }

#ifndef KHAOZ_TEMPORAL_DISPLAY_SIZE
    float displayShare = temporalDisplayShare(inputs, useHistory && !released, min(historyState.x, 1.0), motionPixels,
        reactive);
    if (displayShare > 0.0)
        current.xyz = temporalDisplayCurrent(current.xyz, n.display, displayShare, neighbourMin, neighbourMax);
#endif

    float currentWeight = accumulated > 1.0e-3 ? sampleWeight / (accumulated + sampleWeight) : 1.0;
    float3 resolvedYcc = lerp(clipped, current.xyz, currentWeight);

    TemporalPixel result;
    result.color = fromWeighted(max(yCoCgToRgb(resolvedYcc), float3(0.0)));
    result.alpha = lerp(historyAlpha, current.w, currentWeight);
    result.confidence = movingShare > 0.0 ? MovingShareConfidence
        : min(accumulated + sampleWeight, cap) / MaxAccumulation;
    result.stability = lockValue;
    result.moved = followed ? 3.0 : band ? 2.0 : historyValid && !depthTested ? 1.0 : 0.0;
    result.disocclusion = historyValid && (!onScreen || disoccluded) ? 1.0 : 0.0;
    result.reactive = reactive;
    result.clip = useHistory && clipScale > 1.0 && length(clipped - historyYcc) > ClipFlagMinimumMove ? 1.0 : 0.0;
    result.drift = shimmerRecord.x;
    result.swing = shimmerRecord.y;
    result.shimmer = shimmer;
#ifdef KHAOZ_TEMPORAL_PATH_PROOF
    result.visibilityPath = visibilityPath;
    result.visibilityChange = visibilityChange;
#ifdef KHAOZ_TEMPORAL_FOOTPRINT_PROOF
    result.visibilityFootprint = visibilityFootprint;
#endif
#endif
#ifdef KHAOZ_TEMPORAL_MOTION_PROOF
    result.motionProof = float4(motionPixels, currentWeight, released ? 1.0 : 0.0, shadingFlickerVeto ? 1.0 : 0.0);
#endif
#if defined(KHAOZ_TEMPORAL_FINE_CLASSIFY) || defined(KHAOZ_TEMPORAL_FINE_CLASSIFY_EXPORT)
    uint distrust = (!useHistory ? 1u : 0u) | ((band || followed || carriedBand) ? 2u : 0u)
        | (result.clip > 0.5 ? 4u : 0u) | (visibilityReleased ? 8u : 0u) | (reactive > 0.0 ? 16u : 0u);
    detail.classification = float4(previousUv, motionPixels, float(distrust | (result.stability > 0.0 ? 32u : 0u)));
#elif defined(KHAOZ_TEMPORAL_FINE)
    if (detail.transport.w > 0.5)
    {
        float4 stored = detailRound(float4(result.color, result.alpha));
        float3 currentColour = fromWeighted(max(yCoCgToRgb(current.xyz), float3(0.0)));
        detail.transport.z = detailRetention(stored.rgb, currentColour, detail.mean.rgb, currentWeight, useHistory);
    }
#endif
    return result;
#endif
}
