
// Keep only the carried-lock release arithmetic ordered. Visibility adds another use of this value, which
// exposed different contractions in the fused and split programs on Metal. Unqualified function inputs keep
// precise from propagating into history sampling, reconstruction or surface preparation.
float temporalReleaseLock(float value, float motionPixels, float reactive, float edgeMotion) {
    precise float motionRelease = clamp((motionPixels - LockMotionStartPixels)
        / (LockMotionEndPixels - LockMotionStartPixels), 0.0, 1.0);
    precise float result = value * ((1.0 - motionRelease) * (1.0 - clamp(reactive * LockReactiveRelease, 0.0, 1.0))
        * (1.0 - clamp(edgeMotion * LockEdgeRelease, 0.0, 1.0)));
    return result;
}
