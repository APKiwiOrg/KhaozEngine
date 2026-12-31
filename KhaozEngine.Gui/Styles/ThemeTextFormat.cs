using System;
using System.Numerics;
using KhaozEngine.Render2D.Internal;

namespace KhaozEngine.Gui.Styles;

internal static class ThemeTextFormat
{
    private const float LargestEm = 256;

    internal static CanvasTextFormat CanvasStyle(in TextLook look, float factor) => new(
        Em(look.Size, factor),
        Pixels(look.Spacing, factor),
        (float)Math.Min((double)look.Thicken * factor, CanvasTextFormat.ThickenLimit));

    internal static float Em(float size, float factor) => (float)Math.Min((double)size * factor, LargestEm);

    internal static float Pixels(double units, float factor) =>
        (float)Math.Clamp(units * factor, -CanvasTextFormat.CoordinateLimit, CanvasTextFormat.CoordinateLimit);

    internal static Vector4 Bounds(Vector4 units, float factor) => new(
        Pixels(units.X, factor), Pixels(units.Y, factor), Pixels(units.Z, factor), Pixels(units.W, factor));

    internal static float LineHeight(in TextLook look) => MathF.Floor(look.LineHeight * 64) / 64;

    internal static float BaselineOffset(in TextLook look, NativeFont face)
    {
        Vector2 metrics = face.VerticalMetrics(look.Size);
        float ascent = ThemePixels.Round(metrics.X);
        float descent = ThemePixels.Round(metrics.Y);
        return MathF.Floor((LineHeight(look) + ascent - descent) * 0.5f);
    }
}
