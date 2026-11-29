using System;

namespace KhaozEngine.Render3D.Internal
{
    /// <summary>Bloom thresholds, blur weights and target sizing for the post chain.</summary>
    internal static class BloomMath
    {
        /// <summary>The bright pass uses a smoothstep across threshold plus or minus the knee width to avoid a hard cutoff.</summary>
        public static float KneeWeight(float luma, float threshold, float knee)
        {
            if (knee <= 0f) return luma >= threshold ? 1f : 0f;
            float lo = threshold - knee;
            float hi = threshold + knee;
            if (luma <= lo) return 0f;
            if (luma >= hi) return 1f;
            float t = (luma - lo) / (hi - lo);
            return t * t * (3f - 2f * t); // smoothstep
        }

        /// <summary>Rec. 601 luma weights used by bloom and FXAA.</summary>
        public static float Luma(float r, float g, float b) => 0.299f * r + 0.587f * g + 0.114f * b;

        /// <summary>Symmetric, normalized Gaussian weights with sigma proportional to radius to widen the bloom as radius grows.</summary>
        public static float[] GaussianWeights(int radius)
        {
            if (radius < 0) throw new ArgumentOutOfRangeException(nameof(radius), "radius must be >= 0.");
            var w = new float[2 * radius + 1];
            GaussianWeights(radius, w);
            return w;
        }

        /// <summary>The weights of <see cref="GaussianWeights(int)"/>, written into the first <c>2 * radius + 1</c>
        /// entries of <paramref name="destination"/> without allocating. The post chain keeps one buffer of
        /// <c>2 * MaxRadius + 1</c> and refills it only when the radius changes.</summary>
        public static void GaussianWeights(int radius, Span<float> destination)
        {
            if (radius < 0) throw new ArgumentOutOfRangeException(nameof(radius), "radius must be >= 0.");
            int taps = 2 * radius + 1;
            if (destination.Length < taps)
                throw new ArgumentException($"A radius of {radius} needs {taps} weights.", nameof(destination));
            Span<float> w = destination[..taps];
            if (radius == 0) { w[0] = 1f; return; }

            float sigma = MathF.Max(radius / 2f, 1e-4f);
            float twoSigma2 = 2f * sigma * sigma;
            double sum = 0;
            for (int i = 0; i < taps; i++)
            {
                float x = i - radius;
                float v = MathF.Exp(-(x * x) / twoSigma2);
                w[i] = v;
                sum += v;
            }
            float invSum = (float)(1.0 / sum);
            for (int i = 0; i < taps; i++) w[i] *= invSum;
        }

        /// <summary>The largest blur radius supported by the shader's symmetric weight array.</summary>
        public const int MaxRadius = 8;

        /// <summary>
        /// Half-resolution bloom target size for a <paramref name="fullWidth"/> x <paramref name="fullHeight"/>
        /// internal render target: each axis divided by 2 and rounded UP (odd sizes get one extra texel rather than
        /// losing a row/column of the source), then clamped to at least 1x1 (a 1x1 or degenerate target never
        /// underflows to 0, which would be an invalid GPU texture). Re-derived every resize from the CURRENT
        /// internal target size, so both <see cref="RenderScale.FixedInternal"/> (a constant size) and
        /// <see cref="RenderScale.MatchViewport"/> (resizes with the viewport) stay correct automatically.
        /// </summary>
        public static (int W, int H) HalfResSize(int fullWidth, int fullHeight)
        {
            int w = Math.Max(1, (fullWidth + 1) / 2);
            int h = Math.Max(1, (fullHeight + 1) / 2);
            return (w, h);
        }
    }
}
