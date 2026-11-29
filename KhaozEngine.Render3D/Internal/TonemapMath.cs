using System;

namespace KhaozEngine.Render3D.Internal
{
    /// <summary>CPU mirror of the <c>khaoz.tonemap</c> and <c>TonemapCommonGlsl</c> shader operators.</summary>
    internal static class TonemapMath
    {
        /// <summary>Rec. 601 relative luma, using the same weights as the post chain.</summary>
        public static float Luma(float r, float g, float b) => 0.299f * r + 0.587f * g + 0.114f * b;

        /// <summary>Krzysztof Narkowicz's ACES filmic fit for one scalar channel.</summary>
        public static float AcesFilm(float x)
            => Math.Clamp((x * (2.51f * x + 0.03f)) / (x * (2.43f * x + 0.59f) + 0.14f), 0f, 1f);

        /// <summary>Applies the selected tonemap operator to one channel or to luminance.</summary>
        public static float Curve(float x, int op)
        {
            if (op == 0) return AcesFilm(x);
            if (op == 1) return x / (1f + x);
            return Math.Clamp(x, 0f, 1f);
        }

        /// <summary>Maps one texel, skipping the blend when <paramref name="chroma"/> is zero or less.</summary>
        public static (float R, float G, float B) Map(float r, float g, float b, float exposure, int op, float chroma)
        {
            // max(s.rgb, 0) * Params.x
            float cr = MathF.Max(r, 0f) * exposure;
            float cg = MathF.Max(g, 0f) * exposure;
            float cb = MathF.Max(b, 0f) * exposure;

            // Per-channel operator: the historical look.
            float pr = Curve(cr, op);
            float pg = Curve(cg, op);
            float pb = Curve(cb, op);

            // Params.z == 0 short-circuits to the exact per-channel result (byte-identical default).
            if (chroma <= 0f) return (pr, pg, pb);

            // Hue-preserving: map luminance through the same operator, rescale RGB, hold chromaticity.
            float l = Luma(cr, cg, cb);
            float lm = Curve(l, op);
            float scale = lm / MathF.Max(l, 1e-5f);
            float hr = cr * scale;
            float hg = cg * scale;
            float hb = cb * scale;

            // Fit the whole vector under the display ceiling with one scale, preserving its RGB ratios. Clamping
            // channels independently here is the saturation loss this path exists to avoid.
            float hueCeiling = MathF.Max(1f, MathF.Max(hr, MathF.Max(hg, hb)));
            hr /= hueCeiling;
            hg /= hueCeiling;
            hb /= hueCeiling;

            // mix(perChannel, huePreserving, chroma), then saturate.
            float mr = Math.Clamp(Mix(pr, hr, chroma), 0f, 1f);
            float mg = Math.Clamp(Mix(pg, hg, chroma), 0f, 1f);
            float mb = Math.Clamp(Mix(pb, hb, chroma), 0f, 1f);
            return (mr, mg, mb);
        }

        /// <summary>GLSL <c>mix(a, b, t)</c>: <c>a * (1 - t) + b * t</c>. Kept explicit so the C# mirror matches the
        /// shader's fp evaluation order.</summary>
        static float Mix(float a, float b, float t) => a * (1f - t) + b * t;
    }
}
