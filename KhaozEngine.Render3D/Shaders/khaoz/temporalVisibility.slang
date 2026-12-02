module "khaoz.temporalVisibility";

#ifndef KHAOZ_TEMPORAL_CURRENT_LOADS
#define KHAOZ_TEMPORAL_CURRENT_LOADS 0
#endif
#ifndef KHAOZ_TEMPORAL_PREVIOUS_LOADS
#define KHAOZ_TEMPORAL_PREVIOUS_LOADS 0
#endif
#ifndef KHAOZ_TEMPORAL_DEPTH_LOADS
#define KHAOZ_TEMPORAL_DEPTH_LOADS 0
#endif

public struct TemporalVisibilitySite
{
    public float2 uv;
    public int2 centre;
    public int2 last;
    public float2 previousUv;
    public float expectedDepth;
};

public struct TemporalVisibilityParameters
{
    public float2 size;
    public float2 jitter;
    public float2 previousJitter;
    public float4 currentDepth;
};

public enum TemporalVisibilityPath
{
    Fast,
    Slow,
    SlowBinade,
#ifdef KHAOZ_TEMPORAL_PATH_REASONS
    SlowEdge,
    SlowDeviation,
    SlowBorder,
#endif
};

public enum TemporalVisibilityStatus
{
    Invalid,
    Computed,
    RangeSkipped,
};

public struct TemporalVisibilityRelease
{
    public TemporalVisibilityPath path;
    public TemporalVisibilityStatus status;
    public float signedChange;
    public bool released;
};

struct CurrentAccumulation
{
    float sum;
    float count;
};

struct HistoryAccumulation
{
    float sum;
    float weight;
};

struct HistoryAxisPair
{
    int2 texel;
    int2 origin;
    float2 fraction;
};

static const uint VisibilityCentreFinite = 512u;
static const float VisibilityReleaseThreshold = 0.1;
static const float VisibilityDepthTolerance = 0.02;

public bool temporalVisibilityFiniteDepth(float depth)
{
    return (asuint(depth) & 0x7f800000u) != 0x7f800000u;
}

public uint temporalVisibilityCurrentBit(float depth, float centreDepth, uint index)
{
    float tolerance = VisibilityDepthTolerance * max(centreDepth, 1.0e-5);
    return temporalVisibilityFiniteDepth(depth) && abs(depth - centreDepth) <= tolerance ? 1u << index : 0u;
}

public uint temporalVisibilityCurrentMask(uint accepted, float centreDepth)
{
    return temporalVisibilityFiniteDepth(centreDepth) ? accepted | VisibilityCentreFinite : 0u;
}

public float temporalVisibilityViewDepth(float2 motion, float ndcDepth, float4 depth)
{
    if (abs(motion.x) > 60000.0) return 1.0e30;
    if (depth.x > 0.5)
        return (depth.y * depth.z) / mad(-ndcDepth, depth.z - depth.y, depth.z);
    return mad(ndcDepth, depth.z - depth.y, depth.y);
}

float viewDepthAt(Texture2D<float4> motion, Texture2D<float4> depth, int2 at, float4 depthParameters)
{
    return temporalVisibilityViewDepth(motion.Load(int3(at, 0)).rg, depth.Load(int3(at, 0)).r, depthParameters);
}

[ForceInline]
float2 visibilityHistoryPosition(TemporalVisibilitySite site, TemporalVisibilityParameters parameters, int2 at,
    float2 previousJitterUv)
{
    return mad(((site.previousUv + ((float2(at) + 0.5 - parameters.jitter) / parameters.size))
        - site.uv) + previousJitterUv, parameters.size, float2(-0.5));
}

// FXC's two association orders can round apart at positive powers of two under positive jitter.
public bool temporalVisibilitySlowForBinade(int at, float jitter)
{
    return at > 0 && (at & (at - 1)) == 0 && asint(jitter) > 0;
}

[ForceInline]
HistoryAxisPair historyAxisPair(TemporalVisibilitySite site, TemporalVisibilityParameters parameters, int offset,
    float2 previousJitterUv)
{
    HistoryAxisPair axis;
    axis.texel = clamp(site.centre + int2(offset, offset), int2(0), site.last);
    float2 position = visibilityHistoryPosition(site, parameters, axis.texel, previousJitterUv);
    axis.origin = int2(floor(position));
    axis.fraction = position - float2(axis.origin);
    return axis;
}

public float2 temporalVisibilityTextureSize(Texture2D<float4> texture)
{
    uint width, height;
    texture.GetDimensions(width, height);
    return float2(width, height);
}

public float4 temporalVisibilityGather(Texture2D<float4> texture, SamplerState sampler, int2 corner, float2 size)
{
    __target_switch
    {
    case spirv:
        // slangc 2026.23 infers ImageGatherExtended for GatherRed with a zero offset.
        let sampled = __makeCombinedTextureSampler(texture, sampler);
        let uv = float2(corner) / size;
        let red = 0;
        return spirv_asm { result:$$float4 = OpImageGather $sampled $uv $red; };
    default:
        return texture.GatherRed(sampler, float2(corner) / size);
    }
}

bool holdsDepth(float stored, float expected, float tolerance)
{
    return temporalVisibilityFiniteDepth(stored) && abs(stored - expected) <= tolerance;
}

void addCurrent(inout CurrentAccumulation current, float value)
{
    current.sum += value;
    current.count += 1.0;
}

void addHistory(inout HistoryAccumulation history, float value, float wx, float wy)
{
    // The legacy compiler contracts the sum and the weight as separate FMAs, including in D's slow loop.
    history.sum = mad(value, wx * wy, history.sum);
    history.weight = mad(wx, wy, history.weight);
}

TemporalVisibilityRelease finishVisibility(TemporalVisibilityPath path, CurrentAccumulation current,
    HistoryAccumulation history)
{
    if (!(current.count > 0.0 && history.weight > 0.0))
        return { path, TemporalVisibilityStatus.Invalid, 0.0, false };
    float change = current.sum / current.count - history.sum / history.weight;
    return { path, TemporalVisibilityStatus.Computed, change, abs(change) > VisibilityReleaseThreshold };
}

[ForceInline]
TemporalVisibilityRelease slowVisibility(TemporalVisibilitySite site, TemporalVisibilityParameters parameters, float2 previousJitterUv,
    TemporalVisibilityPath path, Texture2D<float4> motion, Texture2D<float4> sceneDepth,
    Texture2D<float4> currentVisibility, Texture2D<float4> previousVisibility, Texture2D<float4> previousDepth)
{
    float centreDepth = viewDepthAt(motion, sceneDepth, site.centre, parameters.currentDepth);
    if (!temporalVisibilityFiniteDepth(centreDepth) || !temporalVisibilityFiniteDepth(site.expectedDepth))
        return { path, TemporalVisibilityStatus.Invalid, 0.0, false };

    float currentTolerance = VisibilityDepthTolerance * max(centreDepth, 1.0e-5);
    float previousTolerance = VisibilityDepthTolerance * max(site.expectedDepth, 1.0e-5);
    CurrentAccumulation current = { 0.0, 0.0 };
    HistoryAccumulation history = { 0.0, 0.0 };
    for (int y = -1; y <= 1; y++)
    {
        for (int x = -1; x <= 1; x++)
        {
            int2 at = clamp(site.centre + int2(x, y), int2(0), site.last);
            float depth = viewDepthAt(motion, sceneDepth, at, parameters.currentDepth);
            if (!temporalVisibilityFiniteDepth(depth) || !(abs(depth - centreDepth) <= currentTolerance)) continue;
            addCurrent(current, currentVisibility.Load(int3(at, 0)).r);

            float2 position = visibilityHistoryPosition(site, parameters, at, previousJitterUv);
            int2 origin = int2(floor(position));
            float2 fraction = position - float2(origin);
            for (int j = 0; j < 2; j++)
            {
                for (int i = 0; i < 2; i++)
                {
                    int2 corner = clamp(origin + int2(i, j), int2(0), site.last);
                    float wx = i == 0 ? 1.0 - fraction.x : fraction.x;
                    float wy = j == 0 ? 1.0 - fraction.y : fraction.y;
                    float stored = previousDepth.Load(int3(corner, 0)).r;
                    if (!temporalVisibilityFiniteDepth(stored)
                        || !(abs(stored - site.expectedDepth) <= previousTolerance)) continue;
                    addHistory(history, previousVisibility.Load(int3(corner, 0)).r, wx, wy);
                }
            }
        }
    }
    return finishVisibility(path, current, history);
}

#ifdef KHAOZ_TEMPORAL_FOOTPRINT_PROOF
public uint temporalVisibilityFootprint(TemporalVisibilitySite site, TemporalVisibilityParameters parameters,
    TemporalVisibilityPath path, Texture2D<float4> motion, Texture2D<float4> sceneDepth,
    Texture2D<float4> currentVisibility, Texture2D<float4> previousVisibility, Texture2D<float4> previousDepth)
{
    float currentLow = 1.0;
    float currentHigh = 0.0;
    float historyLow = 1.0;
    float historyHigh = 0.0;
    float2 previousJitterUv = parameters.previousJitter / parameters.size;
    for (int y = -1; y <= 1; y++)
        for (int x = -1; x <= 1; x++)
        {
            int2 texel = clamp(site.centre + int2(x, y), int2(0), site.last);
            float value = currentVisibility.Load(int3(texel, 0)).r;
            currentLow = min(currentLow, value);
            currentHigh = max(currentHigh, value);
            if (path != TemporalVisibilityPath.Fast)
            {
                float2 historyUv = site.previousUv + (float2(texel) + 0.5 - parameters.jitter) / parameters.size
                    - site.uv + previousJitterUv;
                int2 origin = int2(floor(historyUv * parameters.size - 0.5));
                for (int j = 0; j < 2; j++)
                    for (int i = 0; i < 2; i++)
                    {
                        float sample = previousVisibility.Load(int3(clamp(origin + int2(i, j), int2(0), site.last), 0)).r;
                        historyLow = min(historyLow, sample);
                        historyHigh = max(historyHigh, sample);
                    }
            }
        }
    if (path == TemporalVisibilityPath.Fast)
    {
        int2 origin = historyAxisPair(site, parameters, 0, previousJitterUv).origin - 1;
        for (int y = 0; y < 4; y++)
            for (int x = 0; x < 4; x++)
            {
                float sample = previousVisibility.Load(int3(origin + int2(x, y), 0)).r;
                historyLow = min(historyLow, sample);
                historyHigh = max(historyHigh, sample);
            }
    }
    if (currentLow != currentHigh || historyLow != historyHigh) return 0u;
    bool released = slowVisibility(site, parameters, previousJitterUv, TemporalVisibilityPath.Slow, motion, sceneDepth,
        currentVisibility, previousVisibility, previousDepth).released;
    return 1u | (currentLow != historyLow ? 2u : 0u) | (released ? 4u : 0u);
}
#endif

#include "temporalVisibility.generated.slang"

[ForceInline]
public TemporalVisibilityRelease temporalVisibilityReleaseChecked(TemporalVisibilitySite site,
    TemporalVisibilityParameters parameters, uint currentMask, Texture2D<float4> motion, Texture2D<float4> sceneDepth,
    Texture2D<float4> currentVisibility, Texture2D<float4> previousVisibility, Texture2D<float4> previousDepth,
    SamplerState sampler)
{
#ifdef KHAOZ_TEMPORAL_DECISION_SLOW
    return slowVisibility(site, parameters, parameters.previousJitter / parameters.size, TemporalVisibilityPath.Slow,
        motion, sceneDepth, currentVisibility, previousVisibility, previousDepth);
#else
    // The diagonal taps carry all three columns and rows because the history position chain is componentwise.
    // Share the normalized jitter in Metal's history position chain so rounding preserves threshold releases.
    float2 previousJitterUv = parameters.previousJitter / parameters.size;
    HistoryAxisPair first = historyAxisPair(site, parameters, -1, previousJitterUv);
    HistoryAxisPair middle = historyAxisPair(site, parameters, 0, previousJitterUv);
    HistoryAxisPair last = historyAxisPair(site, parameters, 1, previousJitterUv);
    bool blockFits = all(first.origin == middle.origin - 1) && all(last.origin == middle.origin + 1)
        && all(middle.origin >= int2(1)) && all(middle.origin <= site.last - 2);
    bool binade = temporalVisibilitySlowForBinade(first.texel.x, parameters.jitter.x)
        || temporalVisibilitySlowForBinade(middle.texel.x, parameters.jitter.x)
        || temporalVisibilitySlowForBinade(last.texel.x, parameters.jitter.x)
        || temporalVisibilitySlowForBinade(first.texel.y, parameters.jitter.y)
        || temporalVisibilitySlowForBinade(middle.texel.y, parameters.jitter.y)
        || temporalVisibilitySlowForBinade(last.texel.y, parameters.jitter.y);
#ifdef KHAOZ_TEMPORAL_IGNORE_BINADE
    binade = false;
#endif
    if (!blockFits || binade)
    {
        TemporalVisibilityPath path = blockFits ? TemporalVisibilityPath.SlowBinade : TemporalVisibilityPath.Slow;
#ifdef KHAOZ_TEMPORAL_PATH_REASONS
        if (!blockFits)
        {
            bool edge = any(site.centre == int2(0)) || any(site.centre == site.last);
            bool consecutive = all(first.origin == middle.origin - 1) && all(last.origin == middle.origin + 1);
            path = edge ? TemporalVisibilityPath.SlowEdge
                : (consecutive ? TemporalVisibilityPath.SlowBorder : TemporalVisibilityPath.SlowDeviation);
        }
#endif
        return slowVisibility(site, parameters, previousJitterUv, path, motion, sceneDepth, currentVisibility, previousVisibility,
            previousDepth);
    }

    const TemporalVisibilityPath fast = TemporalVisibilityPath.Fast;
#if KHAOZ_TEMPORAL_CURRENT_LOADS
    CurrentBlock currentBlock = loadCurrent(currentVisibility, first.texel, middle.texel, last.texel);
#else
    CurrentBlock currentBlock = gatherCurrent(currentVisibility, sampler, first.texel);
#endif

    int2 origin = middle.origin - 1;
#if KHAOZ_TEMPORAL_PREVIOUS_LOADS
    HistoryBlock previous = loadHistory(previousVisibility, origin);
#else
    HistoryBlock previous = gatherHistory(previousVisibility, sampler, origin);
#endif

    if ((currentMask & VisibilityCentreFinite) == 0u || !temporalVisibilityFiniteDepth(site.expectedDepth))
        return { fast, TemporalVisibilityStatus.Invalid, 0.0, false };
    float previousTolerance = VisibilityDepthTolerance * max(site.expectedDepth, 1.0e-5);
    CurrentAccumulation current = sumCurrent(currentBlock, currentMask);
    if (!(current.count > 0.0)) return { fast, TemporalVisibilityStatus.Invalid, 0.0, false };

    // Use sum and count to avoid an extra use of the current mean, which changes Metal's rounding.
    float2 bounds = historyRange(previous);
    if (max(current.sum - bounds.x * current.count, bounds.y * current.count - current.sum)
        <= (VisibilityReleaseThreshold - 1.220703125e-4) * current.count)
        return { fast, TemporalVisibilityStatus.RangeSkipped, 0.0, false };

#if KHAOZ_TEMPORAL_DEPTH_LOADS
    HistoryBlock stored = loadHistory(previousDepth, origin);
#else
    HistoryBlock stored = gatherHistory(previousDepth, sampler, origin);
#endif
    HeldBlock held = heldHistory(stored, site.expectedDepth, previousTolerance);
    HistoryAccumulation history = sumHistory(previous, held, currentMask, first.fraction, middle.fraction, last.fraction);
    return finishVisibility(fast, current, history);
#endif
}
