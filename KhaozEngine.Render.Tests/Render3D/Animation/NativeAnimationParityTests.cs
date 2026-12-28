using System;
using System.Collections.Generic;
using System.Numerics;
using System.Security.Cryptography;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Internal.Animation;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Render3D.Animation
{
    /// <summary>The native evaluator against the C# loops in their portable mode, bit for bit.</summary>
    public class NativeAnimationParityTests
    {
        [NativeFact]
        public void TheSamplerMatchesOverEveryKeyOfTheRig()
        {
            Skeleton skeleton = RepositoryRig.Skeleton;
            foreach (AnimationClip clip in RepositoryRig.Clips)
                AssertSampledAlike(skeleton, clip, RepositoryRig.Times(clip));
        }

        [NativeTheory]
        [InlineData(1, false)]
        [InlineData(2, false)]
        [InlineData(3, true)]
        [InlineData(4, true)]
        public void TheSamplerMatchesOnAwkwardKeys(int seed, bool extreme)
        {
            var times = new List<float> { -1f, 2f, 0.25f, 0.5f };
            var random = new Random(seed);
            for (int i = 0; i <= 40; i++) times.Add(i / 40f);
            for (int i = 0; i < 20; i++) times.Add(random.NextSingle());
            AssertSampledAlike(AdversarialRig.Chain(), AdversarialRig.Clip(seed, extreme), times);
        }

        [NativeFact]
        public void ACrossfadeOverADeepUnevenChainMatches()
        {
            Skeleton skeleton = AdversarialRig.Chain();
            AnimationClip from = AdversarialRig.Clip(1, extreme: false), to = AdversarialRig.Clip(2, extreme: false);
            var native = new AnimationPlayer(skeleton, AnimationEngine.Native);
            var oracle = new AnimationPlayer(skeleton, AnimationEngine.Portable);
            foreach (AnimationPlayer player in new[] { native, oracle })
            {
                player.Play(from);
                player.Update(0.3f);
                player.Play(to, 1f);
            }

            for (int frame = 0; frame < 25; frame++)
            {
                native.Update(0.047f, 1.3f);
                oracle.Update(0.047f, 1.3f);
                AssertPlayersAlike(oracle, native, skeleton, "frame " + frame);
            }
        }

        [NativeFact]
        public void TheRigsFiveClipsPlayLayerAndActAlike()
        {
            Skeleton skeleton = RepositoryRig.Skeleton;
            IReadOnlyList<AnimationClip> clips = RepositoryRig.Clips;
            var native = (Player: new AnimationPlayer(skeleton, AnimationEngine.Native),
                Stack: new LayeredAnimator(skeleton, AnimationEngine.Native));
            var oracle = (Player: new AnimationPlayer(skeleton, AnimationEngine.Portable),
                Stack: new LayeredAnimator(skeleton, AnimationEngine.Portable));
            BoneMask half = BoneMask.Subtree(skeleton, skeleton.NodeCount / 3, 0.6f);
            var locals = new JointPose[skeleton.NodeCount];
            var expected = new Matrix4x4[skeleton.BoneCount];
            var actual = new Matrix4x4[skeleton.BoneCount];

            foreach ((AnimationPlayer player, LayeredAnimator stack) in new[] { native, oracle })
            {
                player.Play(clips[0]);
                stack.AddLayer(clips[3 % clips.Count], LayerMode.Additive, half, 0.4f, 0.7f);
            }

            for (int frame = 0; frame < 90; frame++)
            {
                foreach ((AnimationPlayer player, LayeredAnimator stack) in new[] { native, oracle })
                {
                    if (frame % 17 == 16) player.Play(clips[frame / 17 % clips.Count], 0.25f);
                    if (frame % 31 == 5) stack.PlayAction(clips[frame % clips.Count], half, 0.2f, 0.3f, 1.5f);
                    player.Update(1f / 60f);
                    player.GetLocalPoses(locals);
                    stack.SetBaseLocals(locals);
                    stack.Update(1f / 60f);
                }

                oracle.Stack.GetBonePalette(expected);
                native.Stack.GetBonePalette(actual);
                AnimationBytes.AssertSame<Matrix4x4>(expected, actual, "stack frame " + frame);
                AssertPlayersAlike(oracle.Player, native.Player, skeleton, "player frame " + frame);
            }
        }

        [NativeFact]
        public void TheCommandTraceMatchesAndKeepsItsStoredBytes()
        {
            IReadOnlyList<(string Step, byte[] Bytes)> expected = AnimationTrace.Run(AnimationEngine.Portable);
            IReadOnlyList<(string Step, byte[] Bytes)> actual = AnimationTrace.Run(AnimationEngine.Native);

            Assert.Equal(expected.Count, actual.Count);
            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            for (int i = 0; i < expected.Count; i++)
            {
                Assert.True(expected[i].Bytes.AsSpan().SequenceEqual(actual[i].Bytes),
                    $"step {i}, {expected[i].Step}, differs from the oracle");
                digest.AppendData(actual[i].Bytes);
            }

            // Both engines wrong in the same way would still agree. The stored digest is of the fused runtimes.
            if (NativeFrameMath.FusedTransforms == 1)
                Assert.Equal(FusedTraceDigest, Convert.ToHexStringLower(digest.GetHashAndReset()));
        }

        // An additive layer keeps the clip's first pose from its first read on, so a write before that read counts.
        [NativeTheory]
        [InlineData(false)]
        [InlineData(true)]
        public void AnEditBeforeTheFirstReadReachesTheAdditiveReferenceAlike(bool action)
        {
            float[] expected = Offsets(AnimationEngine.Portable), actual = Offsets(AnimationEngine.Native);
            Assert.Equal([0f, 2f], expected);
            Assert.Equal(expected, actual);

            float[] Offsets(AnimationEngine engine)
            {
                var track = new Vector3Track([0f, 1f], [Vector3.One, Vector3.One], InterpolationMode.Linear);
                var clip = new AnimationClip("offset", 1f, [new JointTrack(101) { Translation = track }]);
                var stack = new LayeredAnimator(BlendFixture.Chain2(), engine);
                if (action) stack.PlayAction(clip, fadeIn: 0f, mode: LayerMode.Additive, hold: true);
                else stack.AddLayer(clip, LayerMode.Additive);
                float rest = BlendFixture.Chain2().ComposeRestPose()[1].M41;

                stack.Update(0.1f);
                track.Values[0] = track.Values[1] = new Vector3(5f, 1f, 1f);
                float first = stack.BonePalette()[1].M41 - rest;
                track.Values[0] = track.Values[1] = new Vector3(7f, 1f, 1f);
                stack.Update(0.1f);
                return [first, stack.BonePalette()[1].M41 - rest];
            }
        }

        const string FusedTraceDigest = "06651e2ef507abaea7a8b26250b946130e17f685b4804b457f1e854dc1027309";

        [NativeTheory]
        [InlineData(0u)]
        [InlineData(1u)]
        public unsafe void ATranslationLerpRoundsAsTheAskedRuntimeDoes(uint fused)
        {
            var skeleton = new Skeleton([-1], [JointPose.Identity], [0], [0]);
            var random = new Random(11);
            var clip = new AnimationClip("", 1f, []);
            var sampled = new JointPose[1];
            for (int i = 0; i < 400; i++)
            {
                Vector3 a = AnimationVectors.Point(random), b = AnimationVectors.Point(random);
                float t = random.NextSingle();
                var keys = new AnimationClip("lerp", 1f,
                    [new JointTrack(0) { Translation = new Vector3Track([0f, 1f], [a, b], InterpolationMode.Linear) }]);
                NativeSkeletonUpload bones = NativeSkeletonUpload.Of(skeleton);
                NativeClipUpload upload = NativeClipUpload.Of(keys, skeleton)!;
                khaoz_animation_refusal refusal;
                fixed (JointPose* into = sampled)
                    Assert.Equal(0, KhaozNative.khaoz_animation_sample(bones.Token, upload.Token, t, fused,
                        (khaoz_animation_pose*)into, 1, &refusal));
                GC.KeepAlive(upload);
                GC.KeepAlive(bones);

                var expected = new Vector3(Lane(a.X, b.X), Lane(a.Y, b.Y), Lane(a.Z, b.Z));
                AnimationBytes.AssertSame<Vector3>([expected], [sampled[0].Translation], $"pair {i}");
                if (fused == NativeFrameMath.FusedTransforms)
                    AnimationBytes.AssertSame<Vector3>([Vector3.Lerp(a, b, t)], [expected], $"runtime, pair {i}");

                float Lane(float from, float to) => fused == 1
                    ? MathF.FusedMultiplyAdd(from, 1f - t, to * t)
                    : from * (1f - t) + to * t;
            }
        }

        static void AssertSampledAlike(Skeleton skeleton, AnimationClip clip, List<float> times)
        {
            var expected = new JointPose[skeleton.NodeCount];
            var actual = new JointPose[skeleton.NodeCount];
            foreach (float time in times)
            {
                AnimationSampler.SampleIntoWith(clip, skeleton, time, expected, AnimationEngine.Portable);
                AnimationSampler.SampleIntoWith(clip, skeleton, time, actual, AnimationEngine.Native);
                AnimationBytes.AssertSame<JointPose>(expected, actual,
                    $"clip {clip.Name}, time {BitConverter.SingleToInt32Bits(time):X8}");
            }
        }

        static void AssertPlayersAlike(AnimationPlayer expected, AnimationPlayer actual, Skeleton skeleton, string at)
        {
            AnimationBytes.AssertSame<float>([expected.Time], [actual.Time], at + " time");
            Assert.Equal(expected.IsBlending, actual.IsBlending);
            var a = new JointPose[skeleton.NodeCount];
            var b = new JointPose[skeleton.NodeCount];
            expected.GetLocalPoses(a);
            actual.GetLocalPoses(b);
            AnimationBytes.AssertSame<JointPose>(a, b, at + " locals");
            AnimationBytes.AssertSame<Matrix4x4>(expected.BonePalette(), actual.BonePalette(), at + " palette");
        }
    }
}
