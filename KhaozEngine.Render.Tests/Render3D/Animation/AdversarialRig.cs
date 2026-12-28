using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Render3D;

namespace KhaozEngine.Tests.Render3D.Animation
{
    /// <summary>A chain deeper than the composer's stack limit, under clips made to separate operation orders.</summary>
    internal static class AdversarialRig
    {
        public const int Nodes = 140;

        public static Skeleton Chain()
        {
            var parents = new int[Nodes];
            var rest = new JointPose[Nodes];
            var logical = new int[Nodes];
            var joints = new int[Nodes];
            var random = new Random(7);
            for (int i = 0; i < Nodes; i++)
            {
                parents[i] = i - 1;
                rest[i] = new JointPose
                {
                    Translation = AnimationVectors.Point(random) * 1e-6f,
                    Rotation = AnimationVectors.Unit(random),
                    Scale = new Vector3(1.001f, 0.999f, i % 9 == 0 ? -1f : 1f),
                };
                logical[i] = i;
                joints[i] = Nodes - 1 - i;
            }
            return new Skeleton(parents, rest, logical, joints);
        }

        /// <summary>Rotations of every awkward kind, sorted times with a repeat, stepped and empty channels, a track
        /// listed twice and one for a node the skeleton does not have. Magnitudes are extreme when asked, which the
        /// composer's chain would turn into infinities.</summary>
        public static AnimationClip Clip(int seed, bool extreme)
        {
            var random = new Random(seed);
            Quaternion[] awkward = AnimationVectors.Quaternions(random: 40);
            var tracks = new List<JointTrack>();
            for (int node = 0; node < Nodes; node++)
            {
                float[] times = { 0f, 0.25f, 0.25f, 0.5f, 0.75f, 1f };
                var rotations = new Quaternion[times.Length];
                var translations = new Vector3[times.Length];
                var scales = new Vector3[times.Length];
                for (int k = 0; k < times.Length; k++)
                {
                    rotations[k] = extreme ? awkward[random.Next(awkward.Length)] : AnimationVectors.Unit(random);
                    translations[k] = AnimationVectors.Point(random) * (extreme ? 1f : 1e-6f);
                    scales[k] = Vector3.One + AnimationVectors.Point(random) * 1e-9f;
                }
                InterpolationMode mode = node % 11 == 0 ? InterpolationMode.Step : InterpolationMode.Linear;
                tracks.Add(new JointTrack(node)
                {
                    Rotation = new QuaternionTrack(times, rotations, mode),
                    Translation = new Vector3Track(times, translations, mode),
                    Scale = node % 7 == 0 ? new Vector3Track([], [], InterpolationMode.Linear)
                        : node % 3 == 0 ? new Vector3Track([0.5f], [scales[0]], InterpolationMode.Linear)
                        : new Vector3Track(times, scales, mode),
                });
            }
            tracks.Add(new JointTrack(5) { Translation = new Vector3Track([0f, 1f], [Vector3.UnitX, Vector3.UnitY], InterpolationMode.Linear) });
            tracks.Add(new JointTrack(9999) { Translation = new Vector3Track([0f], [Vector3.UnitZ], InterpolationMode.Linear) });
            // Scale keys of zero length would collapse the chain, so only the extreme clip keeps the empty channel.
            if (!extreme)
                foreach (JointTrack track in tracks)
                    if (track.Scale is { Times.Length: 0 }) track.Scale = null;
            return new AnimationClip("adversarial-" + seed, 1f, tracks);
        }
    }
}
