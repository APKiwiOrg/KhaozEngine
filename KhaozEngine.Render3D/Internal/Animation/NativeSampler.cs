using System;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Render3D.Internal.Animation;

internal static unsafe class NativeSampler
{
    /// <summary>Samples into one pose per node, or returns false for a clip only the C# loops refuse.</summary>
    internal static bool TrySample(AnimationClip clip, Skeleton skeleton, float time, JointPose[] into)
    {
        NativeSkeletonUpload bones = NativeSkeletonUpload.Of(skeleton);
        NativeClipUpload? keys = NativeClipUpload.Of(clip, skeleton);
        if (keys is null) return false;

        khaoz_animation_refusal refusal;
        int status;
        fixed (JointPose* poses = into)
            status = KhaozNative.khaoz_animation_sample(bones.Token, keys.Token, time, NativeFrameMath.FusedTransforms,
                (khaoz_animation_pose*)poses, (uint)into.Length, &refusal);
        GC.KeepAlive(bones);
        GC.KeepAlive(keys);
        AnimationCall.ThrowIfFailed(status, refusal);
        return true;
    }
}
