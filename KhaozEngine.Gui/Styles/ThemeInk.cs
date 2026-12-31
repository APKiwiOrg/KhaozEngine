using System.Numerics;

namespace KhaozEngine.Gui.Styles;

internal static class ThemeInk
{
    internal static Vector4 Blend(Vector4 from, Vector4 to, float share)
    {
        if (from == to || share == 0) return from;
        if (share == 1) return to;
        float first = from.W * (1 - share), second = to.W * share;
        float alpha = first + second;
        return alpha == 0 ? Vector4.Zero : new(
            (from.X * first + to.X * second) / alpha,
            (from.Y * first + to.Y * second) / alpha,
            (from.Z * first + to.Z * second) / alpha,
            alpha);
    }
}
