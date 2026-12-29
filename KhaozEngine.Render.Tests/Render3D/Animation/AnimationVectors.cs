using System;
using System.Numerics;

namespace KhaozEngine.Tests.Render3D.Animation
{
    /// <summary>Inputs that separate one order of floating point operations from another.</summary>
    internal static class AnimationVectors
    {
        const float SlerpThreshold = 1.0f - 1e-6f;

        public static readonly float[] Factors =
        {
            0f, 1f, 0.5f, 0.1f, 0.37f, 1f / 3f, 0.999999f, 1e-7f, -0.0f, -0.25f, 1.75f, MathF.BitDecrement(1f),
        };

        public static Quaternion[] Quaternions(int random)
        {
            var random1 = new Random(20260713);
            float edge = MathF.Acos(SlerpThreshold);
            var values = new System.Collections.Generic.List<Quaternion>
            {
                Quaternion.Identity,
                -Quaternion.Identity,
                new(0f, 0f, 0f, 0f),
                new(-0f, -0f, -0f, 1f),
                new(0f, 1f, 0f, 0f),
                new(1f, 0f, 0f, -0f),
                new(3e-20f, -4e-20f, 5e-20f, 6e-20f),
                new(1e18f, -2e18f, 3e-5f, 4f),
                new(0.5f, 0.5f, 0.5f, 0.5f),
                new(0.5f, -0.5f, 0.5f, -0.5f),
            };
            // Half angles around the threshold where slerp turns into a straight line.
            foreach (float scale in new[] { 0.25f, 0.999f, 1f, 1.001f, 4f })
                values.Add(new Quaternion(0f, MathF.Sin(edge * scale), 0f, MathF.Cos(edge * scale)));
            for (int i = 0; i < random; i++) values.Add(Unit(random1));
            return values.ToArray();
        }

        public static Quaternion Unit(Random random) => Quaternion.Normalize(new Quaternion(
            Lane(random), Lane(random), Lane(random), Lane(random)));

        public static Vector3 Point(Random random) => new(
            Lane(random) * MathF.Pow(10f, random.Next(-6, 7)),
            Lane(random) * MathF.Pow(10f, random.Next(-6, 7)),
            Lane(random) * MathF.Pow(10f, random.Next(-6, 7)));

        static float Lane(Random random) => (random.NextSingle() * 2f) - 1f;
    }
}
