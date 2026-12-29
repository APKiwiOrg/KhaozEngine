using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text.Json.Nodes;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal.Animation;
using KhaozEngine.Tests.Attachments;
using KhaozEngine.Tests.Gpu;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Render3D.Animation
{
    public class NativeAnimationContractTests
    {
        static Skeleton Two() => BlendFixture.Chain2();

        static AnimationEngine Engine(bool native) => native ? AnimationEngine.Native : AnimationEngine.Managed;

        // Holds node 1 at x. One key is posed in C#, a second one sends the clip to native.
        static AnimationClip Slide(float x, out Vector3Track track, int keys = 1)
        {
            var at = new Vector3(x, 0f, 0f);
            track = keys == 1 ? new Vector3Track([0f], [at], InterpolationMode.Linear)
                : new Vector3Track([0f, 1f], [at, at], InterpolationMode.Linear);
            return new AnimationClip("slide", 1f, new List<JointTrack> { new(101) { Translation = track } });
        }

        static float ChildX(AnimationPlayer player) => player.BonePalette()[1].M41;

        // Which code a process evaluates with is what every other animation test in it rests on.
        [Fact]
        public void ANewPlayerAndStackUseTheEngineThisProcessAsksFor()
        {
            AnimationEngine expected = AnimationTestHost.Requested
                ?? (NativeLibraryGate.Probe().Status == NativeProbeStatus.Ready ? AnimationEngine.Native : AnimationEngine.Managed);

            Assert.Equal(expected, new AnimationPlayer(Two()).Engine);
            Assert.Equal(expected, new LayeredAnimator(Two()).Engine);
        }

        [NativeFact]
        public void AnUpdateAndItsReadsCrossOnce()
        {
            var player = new AnimationPlayer(Two(), AnimationEngine.Native);
            var stack = new LayeredAnimator(Two(), AnimationEngine.Native);
            player.Play(BlendFixture.Lift());
            AnimationLayer layer = stack.AddLayer(BlendFixture.Turn());
            var palette = new Matrix4x4[2];
            for (int frame = 0; frame < 3; frame++)
            {
                int players = player.NativeCrossings, stacks = stack.NativeCrossings;
                player.Update(0.1f);
                player.GetBonePalette(palette);
                player.GetBonePalette(palette);
                stack.Update(0.1f);
                stack.GetBonePalette(palette);
                stack.GetBonePalette(palette);
                Assert.Equal(players + 1, player.NativeCrossings);
                Assert.Equal(stacks + 1, stack.NativeCrossings);
            }

            // A change the next read has to see costs that read one more.
            int before = stack.NativeCrossings;
            layer.Weight = 0.5f;
            stack.GetBonePalette(palette);
            stack.GetBonePalette(palette);
            Assert.Equal(before + 1, stack.NativeCrossings);
        }

        [Fact]
        public void AForwardParentIsRefusedWhenComposedAndStillSamples() => AForwardParentIsRefused(native: false, keys: 2);

        [NativeTheory]
        [InlineData(1)]
        [InlineData(2)]
        public void AForwardParentIsRefusedWhenComposedAndStillSamplesNatively(int keys) =>
            AForwardParentIsRefused(native: true, keys);

        static void AForwardParentIsRefused(bool native, int keys)
        {
            var skeleton = new Skeleton([1, -1], [JointPose.Identity, JointPose.Identity], [100, 101], [0, 1]);
            var player = new AnimationPlayer(skeleton, Engine(native));
            player.Play(Slide(3f, out _, keys));
            player.Update(0.1f);

            var locals = new JointPose[2];
            player.GetLocalPoses(locals);
            Assert.Equal(3f, locals[1].Translation.X);

            var refused = Assert.Throws<SkeletonArgumentException>(() => player.BonePalette());
            Assert.Equal(SkeletonRefusal.InvalidParent, refused.Reason);
            Assert.Equal(0, refused.NodeIndex);
            Assert.Equal(1, refused.ParentIndex);
            Assert.Equal(native && keys > 1, player.NativeCrossings > 0);
        }

        [Fact]
        public void AFaultyInputFailsTheReadAndNeverTheUpdate() => FaultsWaitForTheRead(native: false);

        [NativeFact]
        public void AFaultyInputFailsTheReadAndNeverTheUpdateNatively() => FaultsWaitForTheRead(native: true);

        static void FaultsWaitForTheRead(bool native)
        {
            var palette = new Matrix4x4[2];
            var stack = new LayeredAnimator(Two(), Engine(native));
            AnimationLayer layer = stack.AddLayer(BlendFixture.Lift(), mask: new BoneMask([1f]), weight: 0f);
            stack.Update(0.1f);
            stack.GetBonePalette(palette);   // an idle layer never reads its short mask
            layer.Weight = 1f;
            stack.Update(0.1f);
            Assert.Throws<IndexOutOfRangeException>(() => stack.GetBonePalette(palette));

            var player = new AnimationPlayer(Two(), Engine(native));
            player.Play(new AnimationClip("hole", 1f, new List<JointTrack> { null! }));
            player.Update(0.1f);
            Assert.Throws<NullReferenceException>(() => player.GetBonePalette(palette));

            // Math.Clamp has no bounds for a negative duration.
            player.PlayOnce(new AnimationClip("backwards", -1f, []));
            Assert.Throws<ArgumentException>(() => player.Update(0.1f));
        }

        [NativeFact]
        public void ACallersRewrittenKeysAreSeenOnTheNextUse()
        {
            var player = new AnimationPlayer(Two(), AnimationEngine.Native);
            AnimationClip clip = Slide(1f, out Vector3Track track);
            player.Play(clip);
            Assert.Equal(1f, ChildX(player));

            // One key per channel, rewritten every frame, which a game does with a clip it built.
            for (int frame = 2; frame < 6; frame++)
            {
                track.Values[0] = new Vector3(frame, 0f, 0f);
                player.Update(0.1f);
                Assert.Equal(frame, ChildX(player));
                track.Values[0] = new Vector3(-frame, 0f, 0f);
                Assert.Equal(-frame, ChildX(player));
            }
            Assert.Equal(0, player.NativeCrossings);
        }

        [NativeTheory]
        [InlineData("constructor")]
        [InlineData("channel")]
        [InlineData("list")]
        public void ASecondKeyKeepsAClipOnTheNativePath(string addedAt)
        {
            var single = new Vector3Track([0f], [new Vector3(1f, 0f, 0f)], InterpolationMode.Linear);
            var multiple = new Vector3Track([0f, 1f], [Vector3.Zero, new Vector3(8f, 0f, 0f)], InterpolationMode.Linear);
            var tracks = new List<JointTrack> { new(101) { Translation = addedAt == "constructor" ? multiple : single } };
            var clip = new AnimationClip("switchable", 1f, tracks);
            var player = new AnimationPlayer(Two(), AnimationEngine.Native);
            player.Play(clip);
            player.Update(0.25f);

            if (addedAt != "constructor")
            {
                Assert.Equal(1f, ChildX(player));
                Assert.Equal(0, player.NativeCrossings);
            }

            if (addedAt == "channel") tracks[0].Translation = multiple;
            else if (addedAt == "list") tracks[0] = new JointTrack(101) { Translation = multiple };

            Assert.Equal(2f, ChildX(player));
            Assert.True(player.NativeCrossings > 0);
            int before = player.NativeCrossings;
            tracks[0].Translation = single;
            Assert.Equal(1f, ChildX(player));
            Assert.True(player.NativeCrossings > before);
        }

        [NativeTheory]
        [InlineData(1)]
        [InlineData(2)]
        public void ACallersRewrittenSkeletonIsSeenOnTheNextUse(int keys)
        {
            Skeleton skeleton = Two();
            var player = new AnimationPlayer(skeleton, AnimationEngine.Native);
            player.Play(Slide(1f, out _, keys));
            Assert.Equal(1f, ChildX(player));

            skeleton.RestLocal[0].Translation = new Vector3(10f, 0f, 0f);
            Assert.Equal(11f, ChildX(player));
            skeleton.ParentIndices[1] = -1;
            Assert.Equal(1f, ChildX(player));
            skeleton.JointToNode[1] = 0;
            Assert.Equal(10f, ChildX(player));
            Assert.Equal(keys > 1, player.NativeCrossings > 0);
        }

        [NativeFact]
        public void AWriteIntoALoadedKeyArrayIsNamedByTheCheck()
        {
            Skeleton skeleton = RepositoryRig.Skeleton;
            AnimationClip clip = GltfLoader.LoadAnimations(RepositoryRig.Path)[1];
            var player = new AnimationPlayer(skeleton, AnimationEngine.Native);
            player.Play(clip);
            player.BonePalette();

            int index = 0;
            while (clip.Tracks[index].Rotation is null) index++;
            clip.Tracks[index].Rotation!.Values[0].X += 0.25f;

            var changed = Assert.Throws<LoadedTrackChangedException>(() => player.BonePalette());
            Assert.Equal(clip.Name, changed.ClipName);
            Assert.Equal(index, changed.TrackIndex);
            Assert.Equal("rotation", changed.Channel);
        }

        // Loaded tracks in a caller's clip stay loaded, and whatever replaces one is read again.
        [NativeTheory]
        [InlineData(1)]
        [InlineData(2)]
        public void AReplacedChannelTrackOrListEntryIsSeenOnTheNextUse(int keys)
        {
            Skeleton skeleton = Two();
            var tracks = new List<JointTrack> { new(101) };
            var clip = new AnimationClip("edited", 1f, tracks);
            var player = new AnimationPlayer(skeleton, AnimationEngine.Native);
            player.Play(clip);
            Assert.Equal(0f, ChildX(player));

            tracks[0].Translation = Slide(2f, out _, keys).Tracks[0].Translation;
            Assert.Equal(2f, ChildX(player));
            tracks[0] = Slide(3f, out _, keys).Tracks[0];
            Assert.Equal(3f, ChildX(player));
            tracks.Add(Slide(4f, out _, keys).Tracks[0]);
            Assert.Equal(4f, ChildX(player));
            tracks.RemoveAt(1);
            Assert.Equal(3f, ChildX(player));
            Assert.Equal(keys > 1, player.NativeCrossings > 0);
        }

        [Fact]
        public void OnlyTheLoadersTracksCountAsFixed()
        {
            foreach (AnimationClip clip in RepositoryRig.Clips)
                foreach (JointTrack track in clip.Tracks)
                {
                    Assert.True(track.Translation?.Loaded ?? true);
                    Assert.True(track.Rotation?.Loaded ?? true);
                    Assert.True(track.Scale?.Loaded ?? true);
                }
            Slide(1f, out Vector3Track built);
            Assert.False(built.Loaded);
        }

        // The native composer refuses a parent behind its child, so the loader has to order every skin it reads.
        [Fact]
        public void EverySkinnedModelOfTheRepositoryLoadsWithParentsFirst()
        {
            int skinned = 0;
            foreach (string project in Directory.EnumerateDirectories(SourceSweep.RepositoryRoot()))
            {
                string assets = Path.Combine(project, "assets");
                if (!Directory.Exists(assets)) continue;
                foreach (string file in Directory.EnumerateFiles(assets, "*.glb", SearchOption.AllDirectories))
                {
                    if (!System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(file)).Contains("\"skins\"")) continue;
                    skinned++;
                    Skeleton skeleton = GltfLoader.LoadSkinned(file).Skeleton!;
                    for (int node = 0; node < skeleton.NodeCount; node++)
                        Assert.True(skeleton.ParentIndices[node] < node, $"{file}: node {node}");
                }
            }
            Assert.True(skinned > 0, "no skinned model found");
        }

        [Fact]
        public void ASkinListingChildrenBeforeParentsLoadsAndPoses()
        {
            var file = new SkinnedAttachmentGlbFixture(jointCount: 3);
            file.Nodes[0]!.AsObject().Remove("children");
            file.Nodes[1]!["children"] = new JsonArray(0);
            file.Nodes[2]!["children"] = new JsonArray(1);
            file.Nodes[0]!["translation"] = new JsonArray(0, 0, 1);
            file.Nodes[1]!["translation"] = new JsonArray(0, 1, 0);
            file.Nodes[2]!["translation"] = new JsonArray(1, 0, 0);
            file.Root["scenes"]![0]!["nodes"] = new JsonArray(2, 3);
            file.SetSkinJoints(0, 1, 2);

            Skeleton skeleton = GltfLoader.LoadSkinned(file.Build(), "child-first").Skeleton!;
            Matrix4x4[] palette = new AnimationPlayer(skeleton).BonePalette();

            Assert.Equal(new Vector3(1f, 1f, 1f), palette[0].Translation);
            Assert.Equal(new Vector3(1f, 1f, 0f), palette[1].Translation);
            Assert.Equal(new Vector3(1f, 0f, 0f), palette[2].Translation);
        }
    }

    [Collection("AllocSensitive")]
    public class NativeAnimationAllocationTests
    {
        [NativeFact]
        public void AWarmCrowdAllocatesNothing()
        {
            Skeleton skeleton = RepositoryRig.Skeleton;
            IReadOnlyList<AnimationClip> clips = RepositoryRig.Clips;
            BoneMask half = BoneMask.Subtree(skeleton, skeleton.NodeCount / 3, 1f);
            var locals = new JointPose[skeleton.NodeCount];
            var palette = new Matrix4x4[skeleton.BoneCount];
            var players = new AnimationPlayer[200];
            var stacks = new LayeredAnimator[200];
            for (int i = 0; i < players.Length; i++)
            {
                players[i] = new AnimationPlayer(skeleton, AnimationEngine.Native);
                players[i].Play(clips[i % clips.Count]);
                players[i].Update(i * 0.01f);
                players[i].Play(clips[(i + 1) % clips.Count], 1000f);
                stacks[i] = new LayeredAnimator(skeleton, AnimationEngine.Native);
                stacks[i].AddLayer(clips[2 % clips.Count], LayerMode.Additive, half, 0.5f);
                stacks[i].PlayAction(clips[(i + 2) % clips.Count], half, hold: true);
            }

            void Frame()
            {
                for (int i = 0; i < players.Length; i++)
                {
                    players[i].Update(1f / 60f);
                    players[i].GetLocalPoses(locals);
                    stacks[i].SetBaseLocals(locals);
                    stacks[i].Update(1f / 60f);
                    stacks[i].GetBonePalette(palette);
                    players[i].GetBonePalette(palette);
                }
            }

            // The first frames size the tables, the palettes and the native scratch.
            for (int frame = 0; frame < 4; frame++) Frame();
            AllocAssert.NoPerCallAllocation("one frame of 200 players and stacks", Frame);
        }
    }
}
