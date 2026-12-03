module "khaoz.temporalLockRelease";

// The runtime width is positive, so this opaque sign bit preserves every rounded step.
float ordered(float value, uint widthSign)
{
#ifdef KHAOZ_TEMPORAL_NO_BARRIERS
    return value;
#else
    return asfloat(asuint(value) | widthSign);
#endif
}

public float temporalReleaseLock(float value, float motionPixels, float reactive, float edgeMotion, float internalWidth)
{
    uint widthSign = asuint(internalWidth) >> 31u;
    float moved = ordered(ordered(motionPixels, widthSign) - 1.0, widthSign);
    float motionKeep = ordered(1.0 - clamp(ordered(moved * 0.3333333432674407958984375, widthSign), 0.0, 1.0), widthSign);
    float reactiveKeep = ordered(1.0 - clamp(ordered(reactive, widthSign) * 2.0, 0.0, 1.0), widthSign);
    float edgeKeep = ordered(1.0 - clamp(ordered(edgeMotion, widthSign) * 1.0, 0.0, 1.0), widthSign);
    float keep = ordered(ordered(motionKeep * reactiveKeep, widthSign) * edgeKeep, widthSign);
    return ordered(ordered(value, widthSign) * keep, widthSign);
}
