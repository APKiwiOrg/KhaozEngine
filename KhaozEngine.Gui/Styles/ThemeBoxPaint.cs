using System;
using System.Numerics;
using KhaozEngine.Render2D.Internal;

namespace KhaozEngine.Gui.Styles;

internal sealed class ThemeBoxPaint(CanvasRows rows)
{
    private const uint Snap = CanvasRows.Snap;

    internal static Vector4 Scaled(ThemeCorners radius, float factor) =>
        new Vector4(radius.TopLeft, radius.TopRight, radius.BottomRight, radius.BottomLeft) * factor;

    internal void Shadows(ThemeTable table, Vector4 box, Vector4 radii, ThemeRun from, ThemeRun to,
        float fromPulse, float toPulse, float share, float factor, bool inner)
    {
        ReadOnlySpan<ThemeShadow> first = table.Shadows(from), second = table.Shadows(to);
        uint flags = Snap | (inner ? CanvasRows.InsetShadow : CanvasRows.KnockoutShadow);
        for (int i = Math.Max(first.Length, second.Length) - 1; i >= 0; i--)
        {
            ThemeShadow a = i < first.Length ? first[i] : second[i];
            ThemeShadow b = i < second.Length ? second[i] : first[i];
            Vector4 color = Tint(WithAlpha(a.Color, i < first.Length ? fromPulse : 0),
                WithAlpha(b.Color, i < second.Length ? toPulse : 0), share);
            if (color.W == 0) continue;
            rows.Shadow(box, radii, color, Vector2.Lerp(a.Offset, b.Offset, share) * factor,
                Lerp(a.Spread, b.Spread, share) * factor, Lerp(a.Soft, b.Soft, share) * factor * 0.5f, flags);
        }
    }

    internal void Borders(Vector4 box, Vector4 radii, ThemeBorder from, ThemeBorder to, float share, float factor, float opacity = 1)
    {
        if ((from.Sides | to.Sides) == BorderSides.None) return;
        if (from.Sides == to.Sides || from.Sides == BorderSides.None || to.Sides == BorderSides.None)
        {
            ThemeBorder a = from.Sides == BorderSides.None ? new(to.Width, default, to.Sides, to.Outside) : from;
            ThemeBorder b = to.Sides == BorderSides.None ? new(from.Width, default, from.Sides, from.Outside) : to;
            Border(box, radii, a.Sides, WithAlpha(Tint(a.Color, b.Color, share), opacity), Lerp(a.Width, b.Width, share) * factor,
                Lerp(a.Outside, b.Outside, share) * factor);
            return;
        }

        Border(box, radii, from.Sides, WithAlpha(from.Color, (1 - share) * opacity), from.Width * factor, from.Outside * factor);
        Border(box, radii, to.Sides, WithAlpha(to.Color, share * opacity), to.Width * factor, to.Outside * factor);
    }

    private void Border(Vector4 box, Vector4 radii, BorderSides sides, Vector4 color, float width, float outside)
    {
        if (sides == 0 || color.W <= 0 || width <= 0) return;
        float reach = ThemePixels.Round(outside);
        float pixels = Math.Max(1, ThemePixels.Round(width));
        if (sides == BorderSides.All)
        {
            rows.Box(box + new Vector4(-reach, -reach, reach * 2, reach * 2), default, radii + new Vector4(reach),
                pixels, color, Snap);
            return;
        }
        float w = Math.Min(box.Z + 2 * reach, pixels);
        float h = Math.Min(box.W + 2 * reach, pixels);
        float left = box.X - reach, top = box.Y - reach, right = box.X + box.Z + reach, bottom = box.Y + box.W + reach;
        bool hasTop = (sides & BorderSides.Top) != 0, hasBottom = (sides & BorderSides.Bottom) != 0;
        if (hasTop) rows.Box(new(left, top, right - left, h), color, flags: Snap);
        float topStrip = hasTop ? h : 0;
        if (hasBottom && bottom - top > topStrip)
            rows.Box(new(left, Math.Max(top + topStrip, bottom - h), right - left, Math.Min(h, bottom - top - topStrip)), color, flags: Snap);
        if (hasTop) top += h;
        if (hasBottom) bottom -= h;
        if (bottom <= top) return;
        bool hasLeft = (sides & BorderSides.Left) != 0;
        if (hasLeft) rows.Box(new(left, top, w, bottom - top), color, flags: Snap);
        if ((sides & BorderSides.Right) != 0)
        {
            float start = hasLeft ? Math.Max(left + w, right - w) : right - w;
            if (right > start) rows.Box(new(start, top, right - start, bottom - top), color, flags: Snap);
        }
    }

    internal static Vector4 Tint(Vector4 a, Vector4 b, float share)
    {
        if (a.W == 0) return WithAlpha(b, share);
        if (b.W == 0) return WithAlpha(a, 1 - share);
        return Vector4.Lerp(a, b, share);
    }

    internal static Vector4 WithAlpha(Vector4 color, float opacity)
    {
        color.W *= opacity;
        return color;
    }

    internal static float Lerp(float a, float b, float share) => a + (b - a) * share;
}
