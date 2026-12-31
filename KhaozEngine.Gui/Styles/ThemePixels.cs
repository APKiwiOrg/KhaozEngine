using System;
using System.Numerics;

namespace KhaozEngine.Gui.Styles;

internal static class ThemePixels
{
    internal static float Round(double value) => (float)Math.Floor(value + 0.5);

    internal static Vector4 Bounds(Vector4 bounds, float factor)
    {
        Vector4 scaled = bounds * factor;
        float x = Round(scaled.X), y = Round(scaled.Y);
        float width = Round((double)scaled.X + scaled.Z) - x, height = Round((double)scaled.Y + scaled.W) - y;
        return new(x, y, scaled.Z > 0 ? Math.Max(1, width) : 0, scaled.W > 0 ? Math.Max(1, height) : 0);
    }
}
