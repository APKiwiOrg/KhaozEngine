module "khaoz.temporalParameters";

import khaoz.temporalVisibility;


public struct TemporalResolveParameters
{
    public float4x4 CurrentToPrevious;
    public float4x4 BackgroundToPrevious;
    public float4x4 PreviousProjection;
    public float4 Sizes;
    public float4 Jitter;
    public float4 CurrentDepth;
    public float4 Params;
};

public struct TemporalSurfaceInputs
{
    public Texture2D<float4> sceneDepth;
    public Texture2D<float4> motion;
    public Texture2D<float4> previousDepth;
    public TemporalResolveParameters resolve;
};

public static const float MotionSentinel = 60000.0;
public static const float BackgroundLinearDepth = 1.0e30;

public static const float HalfMax = 65504.0;

public float temporalViewDepth(float2 motion, float ndcDepth, float4 currentDepth)
{
    return temporalVisibilityViewDepth(motion, ndcDepth, currentDepth);
}

// Metal rounds the fused projection before the UV subtraction that feeds the stored edge lock.
[ForceInline]
public float2 temporalUvToNdc(float2 uv)
{
    return mad(uv, float2(2.0, -2.0), float2(-1.0, 1.0));
}

[ForceInline]
public float2 temporalClipToUv(float4 clip)
{
    return mad(clip.xy / clip.w, float2(0.5, -0.5), float2(0.5));
}

public static const float DisocclusionTolerance = 0.02;
public static const float MovingSurfaceInternalPixels = 0.5;
public static const float MovingSurfaceMotionFraction = 0.0009765625;
public static const float MaxAccumulation = 15.0;
public static const float MovingAccumulation = 8.0;
public static const float MotionAccumulationPixels = 16.0;
public static const float GammaStill = 1.5;
public static const float GammaMoving = 0.75;
public static const float GammaMotionPixels = 3.0;
public static const float ReactiveGain = 4.0;
public static const float ReactiveStrength = 0.9;
public static const float LockRidgeAbsolute = 0.02;
public static const float LockRidgeRelative = 0.1;
public static const float LockMotionStartPixels = 1.0;
public static const float LockMotionEndPixels = 4.0;
public static const float LockReactiveRelease = 2.0;
public static const float LockDecay = 0.125;
public static const float LockShimmerGate = 0.5;
public static const float LockShimmerChangeBand = 1.0;
public static const float LockHoldGain = 2.0;
public static const float LockEdgeRelease = 1.0;
public static const float LockEdgeMotionFraction = 0.001953125;
public static const float LockEdgeFloorInternalPixels = 0.001;
public static const float ShadingResetExtents = 0.25;
public static const float ShadingChangeExtents = 0.85;
public static const float ShadingRingPixels = 1.5;
public static const float ShadingRingExtents = 0.25;
public static const float ShadingStrictRingExtents = 1.0;
public static const float ShadingLockRingShare = 0.35;
public static const float ShadingLockPairExtents = 0.75;
public static const float ShadingLockFlatShare = 0.25;
public static const float ShadingMaxUpscale = 1.6;

public static const float ShadingFlickerGate = 0.25;
public static const float ClipFlagMinimumMove = 0.0009765625;
public static const float DilationReachInternalPixels = 1.25;
public static const float WorldMotionMetres = 0.001;
public static const float WorldMotionEyeFraction = 0.00390625;
public static const float FollowedTravelRatio = 2.0;
public static const float FollowedHistoryMotionFraction = 0.5;
public static const float FollowedStillDisplayPixels = 0.1;
public static const float DisocclusionVisibleShare = 0.5;
public static const float MovingShareConfidence = 0.0;
public static const float DisplayKernelConfidenceStart = 0.5;
public static const float DisplayKernelMotionPixels = 2.0;
public static const float DisplayKernelFullWeight = 0.25;
public static const float ChromaPrecisionFloorSteps = 4.0;
public static const float ShimmerFloor = 0.03125;
public static const float ShimmerStillPixels = 0.25;
public static const float ShimmerChangeBand = 3.0;
public static const float ShimmerClipGain = 0.35;
public static const float MaxStillAccumulation = 63.0;
public static const float VisibilityShimmerGate = 0.1;
