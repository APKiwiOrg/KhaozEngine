
const float LockMotionReleaseScale = 0.3333333432674407958984375;
float temporalOrdered(float v) { return uintBitsToFloat(floatBitsToUint(v) | (floatBitsToUint(Sizes.x) >> 31u)); }
float temporalReleaseLock(float value, float motionPixels, float reactive, float edgeMotion) {
    float moved = temporalOrdered(temporalOrdered(motionPixels) - LockMotionStartPixels);
    float motionKeep = temporalOrdered(1.0 - clamp(temporalOrdered(moved * LockMotionReleaseScale), 0.0, 1.0));
    float reactiveKeep = temporalOrdered(1.0 - clamp(temporalOrdered(reactive) * LockReactiveRelease, 0.0, 1.0));
    float edgeKeep = temporalOrdered(1.0 - clamp(temporalOrdered(edgeMotion) * LockEdgeRelease, 0.0, 1.0));
    float keep = temporalOrdered(temporalOrdered(motionKeep * reactiveKeep) * edgeKeep);
    return temporalOrdered(temporalOrdered(value) * keep);
}
