using System;
using System.Collections.Generic;

namespace KhaozEngine.Render3D.Internal.Animation;

internal static class SingleKeyPose
{
    internal static bool CanSample(IReadOnlyList<JointTrack> tracks)
    {
        if (tracks is LoadedJointTracks) return false;
        int count = tracks.Count;
        if (count == 0) return false;
        for (int i = 0; i < count; i++)
        {
            JointTrack track = tracks[i];
            if (track is null || !IsSingleKey(track.Translation) || !IsSingleKey(track.Rotation)
                || !IsSingleKey(track.Scale))
                return false;
        }
        return true;
    }

    static bool IsSingleKey(Vector3Track? track) =>
        track is null || (!track.Loaded && track.Values.Length == 1);

    static bool IsSingleKey(QuaternionTrack? track) =>
        track is null || (!track.Loaded && track.Values.Length == 1);

    internal static bool TryAdvanceClock(ref PlayerState state, float duration, float step)
    {
        // Native and managed floating-point operations can propagate different NaN payloads.
        if (!float.IsFinite(step) || !float.IsFinite(state.ToTime) || !float.IsFinite(duration))
            return false;

        float time = state.ToTime + step;
        state.ToTime = state.Holds ? Math.Clamp(time, 0f, duration) : AnimationSampler.Wrap(time, duration);
        return true;
    }

    internal static bool TrySample(AnimationClip clip, Skeleton skeleton, JointPose[] destination)
    {
        JointPose[] rest = skeleton.RestLocal;
        rest.CopyTo(destination, 0);
        IReadOnlyList<JointTrack> tracks = clip.Tracks;
        int count = tracks.Count;
        for (int i = 0; i < count; i++)
        {
            JointTrack track = tracks[i];
            if (track is null) return Disqualify(clip);

            Vector3Track? translation = track.Translation;
            Vector3Track? scale = track.Scale;
            QuaternionTrack? rotation = track.Rotation;
            if (!IsSingleKey(translation) || !IsSingleKey(rotation) || !IsSingleKey(scale))
                return Disqualify(clip);

            int node = skeleton.NodeForLogicalIndex(track.TargetNode);
            if (node < 0) continue;
            ref JointPose basis = ref rest[node];
            destination[node] = new JointPose
            {
                Translation = translation is null ? basis.Translation : translation.Values[0],
                Rotation = rotation is null ? basis.Rotation : rotation.Values[0],
                Scale = scale is null ? basis.Scale : scale.Values[0],
            };
        }
        return true;
    }

    static bool Disqualify(AnimationClip clip)
    {
        clip.MayBeSingleKeyPose = false;
        return false;
    }
}
