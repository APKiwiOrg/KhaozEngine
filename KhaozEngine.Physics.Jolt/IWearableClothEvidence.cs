using System;
using System.Numerics;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Physics.Jolt;

internal interface IWearableClothEvidence
{
    void Record(in WearableClothFrame frame, in WearableClothStatus raw, in WearableClothStatus result,
        ReadOnlySpan<khaoz_cloth_vertex> native, ReadOnlySpan<Vector3> candidate,
        ReadOnlySpan<Vector3> attemptedMaterial, ReadOnlySpan<Vector3> rawVisible, ReadOnlySpan<Vector3> visible);

    void RecordBind(in WearableClothPose pose, in WearableClothStatus raw, in WearableClothStatus result,
        ReadOnlySpan<Vector3> fitted, ReadOnlySpan<Vector3> seed, ReadOnlySpan<Vector3> rawVisible, ReadOnlySpan<Vector3> visible);
}
