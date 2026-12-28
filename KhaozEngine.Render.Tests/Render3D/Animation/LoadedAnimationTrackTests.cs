using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal.Animation;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Render3D.Animation;

[Collection("AllocSensitive")]
public sealed class LoadedAnimationTrackTests
{
    [Fact]
    public void ALoadedClipsTrackMembershipIsReadOnly()
    {
        IReadOnlyList<JointTrack> tracks = GltfLoader.LoadAnimations(RepositoryRig.Path)[1].Tracks;
        var replacement = new JointTrack(tracks[0].TargetNode);
        if (tracks is IList<JointTrack> generic)
            Assert.Throws<NotSupportedException>(() => { generic[0] = replacement; });
        if (tracks is IList untyped)
            Assert.Throws<NotSupportedException>(() => { untyped[0] = replacement; });
    }

    [NativeFact]
    public void ALoadedClipsReplacedChannelAndItsLaterKeyWritesAreSeenOnRead()
    {
        bool verified = NativeClipUpload.VerifyLoadedTracks;
        NativeClipUpload.VerifyLoadedTracks = false;
        try
        {
            Skeleton skeleton = RepositoryRig.Skeleton;
            AnimationClip clip = GltfLoader.LoadAnimations(RepositoryRig.Path)[1];
            JointTrack track = clip.Tracks.First(t => skeleton.NodeForLogicalIndex(t.TargetNode) >= 0);
            int node = skeleton.NodeForLogicalIndex(track.TargetNode);
            var player = new AnimationPlayer(skeleton, AnimationEngine.Native);
            var locals = new JointPose[skeleton.NodeCount];
            player.Play(clip);
            player.Update(0f);
            player.GetLocalPoses(locals);

            Vector3 replacement = locals[node].Translation + Vector3.One;
            var channel = new Vector3Track([0f], [replacement], InterpolationMode.Linear);
            track.Translation = channel;
            player.GetLocalPoses(locals);
            Assert.Equal(replacement, locals[node].Translation);

            Vector3 edited = replacement + Vector3.UnitX;
            channel.Values[0] = edited;
            player.GetLocalPoses(locals);
            Assert.Equal(edited, locals[node].Translation);
        }
        finally
        {
            NativeClipUpload.VerifyLoadedTracks = verified;
        }
    }
}
