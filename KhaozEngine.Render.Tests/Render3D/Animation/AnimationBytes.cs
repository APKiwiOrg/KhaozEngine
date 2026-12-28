using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Render3D.Animation
{
    internal static class AnimationBytes
    {
        /// <summary>Equality by bits. A failure names the first element and lane that differ.</summary>
        public static void AssertSame<T>(ReadOnlySpan<T> expected, ReadOnlySpan<T> actual, string at) where T : unmanaged
        {
            ReadOnlySpan<int> a = MemoryMarshal.Cast<T, int>(expected), b = MemoryMarshal.Cast<T, int>(actual);
            Assert.Equal(a.Length, b.Length);
            if (a.SequenceEqual(b)) return;
            int lanes = a.Length / expected.Length;
            for (int i = 0; i < a.Length; i++)
                if (a[i] != b[i])
                    Assert.Fail($"{at}: element {i / lanes}, lane {i % lanes}: expected {a[i]:X8}, got {b[i]:X8}");
        }

        public static void Append<T>(Stream into, ReadOnlySpan<T> values) where T : unmanaged =>
            into.Write(MemoryMarshal.AsBytes(values));
    }

    /// <summary>The repository's rig: 65 joints and five clips.</summary>
    internal static class RepositoryRig
    {
        public static string Path => System.IO.Path.Combine(
            SourceSweep.RepositoryRoot(), "KhaozEngine.Showcase", "assets", "character", "Player.glb");

        static readonly Lazy<(Skeleton, IReadOnlyList<AnimationClip>)> Loaded =
            new(() => (GltfLoader.LoadSkinned(Path).Skeleton!, GltfLoader.LoadAnimations(Path)));

        public static Skeleton Skeleton => Loaded.Value.Item1;
        public static IReadOnlyList<AnimationClip> Clips => Loaded.Value.Item2;

        /// <summary>Every key time of a clip, the floats next to it, the middles between keys and the outside.</summary>
        public static List<float> Times(AnimationClip clip)
        {
            var keys = new SortedSet<float> { 0f, clip.Duration };
            foreach (JointTrack track in clip.Tracks)
            {
                foreach (float time in track.Translation?.Times ?? []) keys.Add(time);
                foreach (float time in track.Rotation?.Times ?? []) keys.Add(time);
                foreach (float time in track.Scale?.Times ?? []) keys.Add(time);
            }

            var times = new List<float> { -0.1f, clip.Duration + 0.1f };
            float previous = float.NaN;
            foreach (float key in keys)
            {
                times.Add(key);
                times.Add(MathF.BitDecrement(key));
                times.Add(MathF.BitIncrement(key));
                if (!float.IsNaN(previous)) times.Add((previous + key) * 0.5f);
                previous = key;
            }
            return times;
        }
    }
}
