using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Render2D.Internal;
using static KhaozEngine.Native.Interop.khaoz_canvas_flags;

namespace KhaozEngine.Tests.Render3D;

internal static partial class CanvasShapeReference
{
    static Func<int, int, Vector4> Shadow(CanvasRows rows, string kind)
    {
        bool inset = kind == "shadow-inset";
        bool knockout = kind == "shadow-cutout";
        uint flags = inset ? (uint)KHAOZ_CANVAS_SHADOW_INSIDE : knockout ? (uint)KHAOZ_CANVAS_SHADOW_KNOCKOUT : 0;
        var bounds = new Vector4(3, 2, 7, 8);
        var radii = new Vector4(0, 1, 3.5f, 2);
        var shift = new Vector2(0.65f, 1.15f);
        float spread = inset ? 1.1f : -0.4f;
        float sigma = kind == "shadow-solid" ? 0 : inset ? 0.95f : 1.4f;
        var color = new Vector4(0.52f, 0.21f, 0.79f, 0.9f);
        rows.Shadow(bounds, radii, color, shift, spread, sigma, flags);

        float grow = inset ? -spread : spread;
        var source = bounds + new Vector4(shift.X - grow, shift.Y - grow, 2 * grow, 2 * grow);
        var maximum = new Vector4(0.5f * MathF.Min(source.Z, source.W));
        var corners = Vector4.Clamp(radii + new Vector4(grow), Vector4.Zero, maximum);
        var gaussian = GaussianSamples(sigma);
        var premultiplied = Premultiply(color);
        return (x, y) => Integrate(x, y, point =>
        {
            bool original = InRounded(bounds, radii, point);
            if (inset && !original || knockout && original)
                return Vector4.Zero;
            if (sigma == 0)
                return InRounded(source, corners, point) ? premultiplied : Vector4.Zero;
            float blurred = 0;
            foreach (var (offset, weight) in gaussian)
                if (InRounded(source, corners, point + offset))
                    blurred += weight;
            return premultiplied * (inset ? 1 - blurred : blurred);
        });
    }

    static List<(Vector2 Offset, float Weight)> GaussianSamples(float sigma)
    {
        const int Steps = 24;
        var samples = new List<(Vector2 Offset, float Weight)>(Steps * Steps);
        float sum = 0;
        for (int y = 0; y < Steps; y++)
        for (int x = 0; x < Steps; x++)
        {
            var point = (new Vector2(x + 0.5f, y + 0.5f) / Steps - new Vector2(0.5f)) * 8;
            float weight = MathF.Exp(-0.5f * point.LengthSquared());
            samples.Add((point * sigma, weight));
            sum += weight;
        }
        for (int i = 0; i < samples.Count; i++)
            samples[i] = (samples[i].Offset, samples[i].Weight / sum);
        return samples;
    }
}
