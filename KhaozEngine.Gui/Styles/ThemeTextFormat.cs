using System;
using System.Numerics;
using KhaozEngine.Render2D.Internal;

namespace KhaozEngine.Gui.Styles;

internal static class ThemeTextFormat
{
    internal static CanvasTextFormat CanvasStyle(in TextLook look, float factor) => new CanvasTextFormat(
        Em(look.Size, factor),
        Pixels(look.Spacing, factor),
        (float)Math.Min((double)look.Thicken * factor, CanvasTextFormat.ThickenLimit))
        { EqualFigures = look.EqualFigures };

    internal static CanvasTextOutline Outline(in TextLook look, float factor, float opacity) =>
        new(Edge(look.OutlineWidth, factor), ThemeBoxPaint.WithAlpha(look.OutlineColor, opacity));

    internal static CanvasTextShadows Shadows(in TextLook look, float factor, float opacity, Vector2 place) =>
        look.HasShadow ? new(Shadow(look.Shadow, factor, opacity, place), Shadow(look.SecondShadow, factor, opacity, place)) : default;

    private static CanvasTextShadow Shadow(in ThemeShadow shadow, float factor, float opacity, Vector2 place)
    {
        if (shadow.Color.A == 0) return default;
        Vector2 offset = shadow.Offset;
        var target = new Vector2(Pixels(place.X + (double)offset.X * factor, 1), Pixels(place.Y + (double)offset.Y * factor, 1));
        return new(target - place, Edge(shadow.Soft, factor), ThemeBoxPaint.WithAlpha(shadow.Color, opacity));
    }

    internal static float BaselineAt(double top, double above, float factor) => (float)Math.Floor((top + above) * factor + 0.5);

    private static float Edge(float units, float factor) =>
        (float)Math.Min((double)units * factor, CanvasTextFormat.EdgeLimit);

    internal static float Em(float size, float factor) => (float)Math.Min((double)size * factor, CanvasTextFormat.EmLimit);

    internal static float Pixels(double units, float factor) =>
        (float)Math.Clamp(units * factor, -CanvasTextFormat.CoordinateLimit, CanvasTextFormat.CoordinateLimit);

    internal static Vector4 Bounds(Vector4 units, float factor) => new(
        Pixels(units.X, factor), Pixels(units.Y, factor), Pixels(units.Z, factor), Pixels(units.W, factor));

    internal static float LineHeight(in TextLook look) => MathF.Floor(look.LineHeight * 64) / 64;

    internal static float BaselineOffset(in TextLook look, NativeFont face, float scale = 1)
    {
        Vector2 metrics = face.VerticalMetrics(look.Size * scale);
        // CSS line boxes use pixel-rounded font metrics before positioning the baseline.
        float ascent = ThemePixels.Round(metrics.X);
        float descent = ThemePixels.Round(metrics.Y);
        return MathF.Floor((LineHeight(look) * scale + ascent - descent) * 0.5f);
    }
}
