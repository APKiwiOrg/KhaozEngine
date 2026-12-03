module "khaoz.temporalSurface";

import khaoz.temporalParameters;

float temporalNarrowThere(TemporalSurfaceInputs inputs, int2 at, bool current)
{
    return current ? temporalViewDepth(inputs.motion.Load(int3(at, 0)).rg, inputs.sceneDepth.Load(int3(at, 0)).r, inputs.resolve.CurrentDepth)
        : inputs.previousDepth.Load(int3(at, 0)).r;
}

public float temporalLuma(float3 c) { return dot(c, float3(0.2126, 0.7152, 0.0722)); }
public float3 toWeighted(float3 c) { return c / (1.0 + temporalLuma(c)); }
public float3 fromWeighted(float3 w) { return w / max(1.0 - temporalLuma(w), 1.0e-4); }
public float3 rgbToYCoCg(float3 c)
{
    return float3(mad(0.25, c.b, mad(0.25, c.r, 0.5 * c.g)),
        mad(0.5, c.r, -0.5 * c.b), mad(-0.25, c.b, mad(-0.25, c.r, 0.5 * c.g)));
}
public float3 yCoCgToRgb(float3 c) { return float3(c.x + c.y - c.z, c.x + c.z, c.x - c.y - c.z); }

public float3 temporalWeighted(float3 c) { return toWeighted(min(max(c, float3(0.0)), float3(HalfMax))); }

public float temporalReactiveDifference(float3 weightedColor, float3 opaqueColor)
{
    return abs(temporalLuma(weightedColor) - temporalLuma(temporalWeighted(opaqueColor)));
}

public int2 temporalNeighbourTexel(int2 centreTexel, int x, int y, int2 maxTexel)
{
    return clamp(centreTexel + int2(x, y), int2(0), maxTexel);
}
public int2 temporalFirstTexel(int2 centreTexel, int2 maxTexel)
{
    return temporalNeighbourTexel(centreTexel, -1, -1, maxTexel);
}
public int2 temporalNextTexel(int2 centreTexel, int x, int y, int2 maxTexel)
{
    int2 next = x == 1 ? int2(-1, min(y + 1, 1)) : int2(x + 1, y);
    return temporalNeighbourTexel(centreTexel, next.x, next.y, maxTexel);
}

public void temporalDilate(int2 texel, float viewDepth, inout float closestDepth, inout int2 closestTexel)
{
    if (viewDepth < closestDepth)
    {
        closestDepth = viewDepth;
        closestTexel = texel;
    }
}

void temporalReprojectSurface(TemporalSurfaceInputs inputs, float2 sampleInternal, float2 motion, float depth, bool isBackground, float2 internalSize,
    out float expectedDepth, out bool depthTested, out float travel)
{
    expectedDepth = BackgroundLinearDepth;
    depthTested = true;
    travel = 0.0;
    if (!isBackground)
    {
        float2 sampleUv = sampleInternal / internalSize;
        float2 sampleNdc = temporalUvToNdc(sampleUv);
        float clipW = inputs.resolve.CurrentDepth.x > 0.5 ? depth : 1.0;
        float4 previousView = mul(inputs.resolve.CurrentToPrevious, float4(sampleNdc * clipW, depth, 1.0));
        expectedDepth = -previousView.z;
        float4 staticClip = mul(inputs.resolve.PreviousProjection, previousView);
        depthTested = false;
        travel = 1.0e30;
        if (staticClip.w > 1.0e-6)
        {
            float2 staticUv = temporalClipToUv(staticClip);
            float2 surfaceMotion = (staticUv - (sampleUv - motion)) * internalSize;
            float movingThreshold = mad(length(motion * internalSize), MovingSurfaceMotionFraction,
                MovingSurfaceInternalPixels);
            travel = length(surfaceMotion);
            depthTested = travel <= movingThreshold;
        }
    }
}

public bool temporalNarrowDepth(TemporalSurfaceInputs inputs, int2 texel, float depth, int2 maxTexel, bool current)
{
    float limit = 1.0 - DisocclusionTolerance;
    bool run[8];
    for (int i = 0; i < 8; i++)
    {
        int stride = (i & 1) + 1;
        int2 offset = i < 2 ? int2(-stride, 0) : i < 4 ? int2(stride, 0)
            : i < 6 ? int2(0, -stride) : int2(0, stride);
        float there = temporalNarrowThere(inputs, clamp(texel + offset, int2(0), maxTexel), current);
        run[i] = !(depth < there * limit || there < depth * limit);
    }
    bool narrowRow = !(run[0] && run[2]) && !(run[0] && run[1]) && !(run[2] && run[3]);
    bool narrowColumn = !(run[4] && run[6]) && !(run[4] && run[5]) && !(run[6] && run[7]);
    return narrowRow || narrowColumn;
}

public struct TemporalSurface
{
    public float2 motion;
    public bool background;
    public float expectedDepth;
    public bool depthTested;
    public bool nearerMoved;
    public bool band;
    public bool followed;
    public bool ownReprojected;
    public bool narrowMoving;
    public bool movingEdge;
    public float edgeMotion;
    public uint visibilityMask;
};

public TemporalSurface temporalPrepareSurface(TemporalSurfaceInputs inputs, int2 centreTexel, int2 closestTexel, float closestDepth, int2 maxTexel,
    uint visibilityMask)
    {
    float2 internalSize = inputs.resolve.Sizes.xy;
    float2 jitter = inputs.resolve.Jitter.xy;
    bool historyValid = inputs.resolve.Jitter.w > 0.5;

    float2 closestSample = float2(centreTexel) + 0.5 - jitter;
    float2 closestMotion = float2(0.0);
    bool closestIsBackground = true;
    if (closestDepth < 2.0 * BackgroundLinearDepth)
    {
        closestSample = float2(closestTexel) + 0.5 - jitter;
        closestMotion = inputs.motion.Load(int3(closestTexel, 0)).rg;
        closestIsBackground = abs(closestMotion.x) > MotionSentinel;
    }
    float2 centreSample = float2(centreTexel) + 0.5 - jitter;
    float2 centreMotion = inputs.motion.Load(int3(centreTexel, 0)).rg;
    bool centreIsBackground = abs(centreMotion.x) > MotionSentinel;
    float centreDepth = temporalViewDepth(centreMotion, inputs.sceneDepth.Load(int3(centreTexel, 0)).r, inputs.resolve.CurrentDepth);

    float expectedDepth;
    bool depthTested;
    float travel;
    temporalReprojectSurface(inputs, closestSample, closestMotion, closestDepth, closestIsBackground, internalSize,
        expectedDepth, depthTested, travel);

    float edgeMotion = 0.0;
    float centreScreenMotion = 0.0;
    if (!closestIsBackground)
    {
        float2 centreOwn = centreMotion;

        if (centreIsBackground && inputs.resolve.Params.y > 0.5)
        {
            centreOwn = float2(0.0);
        } else if (centreIsBackground)
        {
            float2 centreUv = (float2(centreTexel) + 0.5 - jitter) / internalSize;
            float2 centreNdc = temporalUvToNdc(centreUv);
            float4 centrePrevious = mul(inputs.resolve.BackgroundToPrevious, float4(centreNdc, 1.0, 1.0));
            // Round the projected UV before subtracting it to preserve subpixel edge motion on Metal.
            centreOwn = centrePrevious.w > 1.0e-6
                ? centreUv - temporalClipToUv(centrePrevious)
                : float2(2.0);
        }
        edgeMotion = length((closestMotion - centreOwn) * internalSize);
        centreScreenMotion = length(centreOwn * internalSize);
    }
    bool movingEdge = edgeMotion > max(LockEdgeFloorInternalPixels,
        length(closestMotion * internalSize) * LockEdgeMotionFraction);

    bool centreFarther = centreDepth > closestDepth * (1.0 + DisocclusionTolerance);
    bool ownReprojected = !depthTested && edgeMotion > DilationReachInternalPixels && centreFarther;
    float closestScreenMotion = length(closestMotion * internalSize);
    float worldMetres = WorldMotionMetres + WorldMotionEyeFraction * inputs.resolve.Params.z;
    bool nearerMoved = !depthTested || travel > worldMetres * inputs.resolve.PreviousProjection[0][0] * internalSize.x * 0.5
        / (inputs.resolve.CurrentDepth.x > 0.5 ? closestDepth : 1.0) + closestScreenMotion * MovingSurfaceMotionFraction;
    bool band = historyValid && !ownReprojected && nearerMoved
        && (movingEdge ? centreScreenMotion > closestScreenMotion && centreFarther
            : travel > FollowedTravelRatio * closestScreenMotion);
    bool nearerNarrow = (ownReprojected || band) && temporalNarrowDepth(inputs, closestTexel, closestDepth, maxTexel, true);
    bool narrowMoving = ownReprojected && nearerNarrow;
    band = band && !nearerNarrow;
    bool followed = band && !movingEdge;

    if (historyValid && movingEdge && !band && !ownReprojected && !nearerMoved && !centreIsBackground)
    {
        float centreExpected;
        bool centreTested;
        float centreTravel;
        temporalReprojectSurface(inputs, centreSample, centreMotion, centreDepth, false, internalSize, centreExpected,
            centreTested, centreTravel);
        band = centreTravel > FollowedTravelRatio * centreScreenMotion
            && centreTravel > worldMetres * inputs.resolve.PreviousProjection[0][0] * internalSize.x * 0.5
                / (inputs.resolve.CurrentDepth.x > 0.5 ? centreDepth : 1.0) + centreScreenMotion * MovingSurfaceMotionFraction;
    }
    TemporalSurface surface;
    surface.motion = closestMotion;
    surface.background = closestIsBackground;
    if (ownReprojected)
    {
        temporalReprojectSurface(inputs, centreSample, centreMotion, centreDepth, centreIsBackground, internalSize,
            expectedDepth, depthTested, travel);
        surface.motion = centreMotion;
        surface.background = centreIsBackground;
    }

    if (surface.background && inputs.resolve.Params.y > 0.5)
    {
        surface.motion = float2(0.0);
        surface.background = false;
    }
    surface.expectedDepth = expectedDepth;
    surface.depthTested = depthTested;
    surface.nearerMoved = nearerMoved;
    surface.band = band;
    surface.followed = followed;
    surface.ownReprojected = ownReprojected;
    surface.narrowMoving = narrowMoving;
    surface.movingEdge = movingEdge;
    surface.edgeMotion = edgeMotion;
    surface.visibilityMask = visibilityMask;
    return surface;
}

static const int SurfaceBackground = 1;
static const int SurfaceDepthTested = 2;
static const int SurfaceNearerMoved = 4;
static const int SurfaceBand = 8;
static const int SurfaceFollowed = 16;
static const int SurfaceOwnReprojected = 32;
static const int SurfaceNarrowMoving = 64;
static const int SurfaceMovingEdge = 128;

public float4 temporalStoreSurface(TemporalSurface s)
{
    int flags = (s.background ? SurfaceBackground : 0) | (s.depthTested ? SurfaceDepthTested : 0)
        | (s.nearerMoved ? SurfaceNearerMoved : 0) | (s.band ? SurfaceBand : 0) | (s.followed ? SurfaceFollowed : 0)
        | (s.ownReprojected ? SurfaceOwnReprojected : 0) | (s.narrowMoving ? SurfaceNarrowMoving : 0)
        | (s.movingEdge ? SurfaceMovingEdge : 0);
    return float4(s.motion, float(flags), float(s.visibilityMask));
}

public TemporalSurface temporalStoredSurface(float4 motionAndFlags, float expectedDepth, float edgeMotion)
{
    int flags = int(motionAndFlags.z + 0.5);
    TemporalSurface s;
    s.motion = motionAndFlags.xy;
    s.background = (flags & SurfaceBackground) != 0;
    s.expectedDepth = expectedDepth;
    s.depthTested = (flags & SurfaceDepthTested) != 0;
    s.nearerMoved = (flags & SurfaceNearerMoved) != 0;
    s.band = (flags & SurfaceBand) != 0;
    s.followed = (flags & SurfaceFollowed) != 0;
    s.ownReprojected = (flags & SurfaceOwnReprojected) != 0;
    s.narrowMoving = (flags & SurfaceNarrowMoving) != 0;
    s.movingEdge = (flags & SurfaceMovingEdge) != 0;
    s.edgeMotion = edgeMotion;
    s.visibilityMask = uint(motionAndFlags.w + 0.5);
    return s;
}
