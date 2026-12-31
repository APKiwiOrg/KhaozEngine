using System;
using System.Numerics;
using KhaozEngine.Render2D.Internal;

namespace KhaozEngine.Gui.Styles;

internal sealed class ThemeBoxPaint(CanvasRows rows)
{
    private const uint Snap = CanvasRows.Snap;

    internal static Vector4 Scaled(ThemeCorners radius, float factor) =>
        new Vector4(radius.TopLeft, radius.TopRight, radius.BottomRight, radius.BottomLeft) * factor;

    internal void Fill(ThemeTable table, Vector4 box, Vector4 radii, ThemeFill from, ThemeFill to, float share)
    {
        if (from.Kind == FillKind.None && to.Kind == FillKind.None) return;
        ReadOnlySpan<ThemeStop> first = table.Stops(from.Stops), second = table.Stops(to.Stops);
        if (first.IsEmpty && second.IsEmpty)
        {
            Vector4 color = Tint(from.Color, to.Color, share);
            if (color.W > 0) rows.Box(box, color, radii, flags: Snap);
            return;
        }

        ReadOnlySpan<ThemeStop> pattern = first.Length >= second.Length ? first : second;
        Span<CanvasGradientStop> stops = stackalloc CanvasGradientStop[pattern.Length];
        for (int i = 0; i < pattern.Length; i++)
        {
            float at = first.Length == second.Length ? Lerp(first[i].Offset, second[i].Offset, share) : pattern[i].Offset;
            Vector4 a = first.Length == second.Length ? first[i].Color : At(first, from.Color, at);
            Vector4 b = first.Length == second.Length ? second[i].Color : At(second, to.Color, at);
            stops[i] = new(at, Tint(a, b, share));
        }

        FillKind fromKind = first.IsEmpty ? to.Kind : from.Kind;
        FillKind toKind = second.IsEmpty ? from.Kind : to.Kind;
        FillKind kind = share < 0.5f ? fromKind : toKind;
        Vector4 geometry = kind switch
        {
            FillKind.FromCentre => new(box.X + box.Z * 0.5f, box.Y + box.W * 0.5f, box.Z * 0.5f, box.W * 0.5f),
            _ when fromKind != FillKind.FromCentre && toKind != FillKind.FromCentre =>
                new(box.X, box.Y, Lerp(fromKind == FillKind.FromLeft ? box.Z : 0, toKind == FillKind.FromLeft ? box.Z : 0, share),
                    Lerp(fromKind == FillKind.FromTop ? box.W : 0, toKind == FillKind.FromTop ? box.W : 0, share)),
            FillKind.FromLeft => new(box.X, box.Y, box.Z, 0),
            _ => new(box.X, box.Y, 0, box.W),
        };
        uint fill = rows.Tables.Gradient(geometry, stops, radial: kind == FillKind.FromCentre);
        rows.Box(box, default, radii, flags: Snap, fill: fill);
    }

    internal void Shadows(ThemeTable table, Vector4 box, Vector4 radii, ThemeRun from, ThemeRun to,
        float fromPulse, float toPulse, float share, float factor, bool inner)
    {
        ReadOnlySpan<ThemeShadow> first = table.Shadows(from), second = table.Shadows(to);
        uint flags = Snap | (inner ? CanvasRows.InsetShadow : CanvasRows.KnockoutShadow);
        for (int i = 0; i < Math.Max(first.Length, second.Length); i++)
        {
            ThemeShadow a = i < first.Length ? first[i] : second[i];
            ThemeShadow b = i < second.Length ? second[i] : first[i];
            Vector4 color = Tint(WithAlpha(a.Color, i < first.Length ? fromPulse : 0),
                WithAlpha(b.Color, i < second.Length ? toPulse : 0), share);
            if (color.W == 0) continue;
            rows.Shadow(box, radii, color, Vector2.Lerp(a.Offset, b.Offset, share) * factor,
                Lerp(a.Spread, b.Spread, share) * factor, Lerp(a.Soft, b.Soft, share) * factor, flags);
        }
    }

    internal void Borders(Vector4 box, Vector4 radii, ThemeBorder from, ThemeBorder to, float share, float factor)
    {
        if ((from.Sides | to.Sides) == BorderSides.None) return;
        if (from.Sides == to.Sides || from.Sides == BorderSides.None || to.Sides == BorderSides.None)
        {
            ThemeBorder a = from.Sides == BorderSides.None ? new(to.Width, default, to.Sides, to.Outside) : from;
            ThemeBorder b = to.Sides == BorderSides.None ? new(from.Width, default, from.Sides, from.Outside) : to;
            Border(box, radii, a.Sides, Tint(a.Color, b.Color, share), Lerp(a.Width, b.Width, share) * factor,
                Lerp(a.Outside, b.Outside, share) * factor);
            return;
        }

        BorderSides common = from.Sides & to.Sides;
        Border(box, radii, common, Tint(from.Color, to.Color, share), Lerp(from.Width, to.Width, share) * factor,
            Lerp(from.Outside, to.Outside, share) * factor);
        Border(box, radii, from.Sides & ~common, WithAlpha(from.Color, 1 - share), from.Width * factor, from.Outside * factor);
        Border(box, radii, to.Sides & ~common, WithAlpha(to.Color, share), to.Width * factor, to.Outside * factor);
    }

    private void Border(Vector4 box, Vector4 radii, BorderSides sides, Vector4 color, float width, float outside)
    {
        if (sides == 0 || color.W <= 0 || width <= 0) return;
        float reach = MathF.Round(outside);
        if (sides == BorderSides.All)
        {
            var corners = new Vector4(RadiusOutside(radii.X, reach), RadiusOutside(radii.Y, reach),
                RadiusOutside(radii.Z, reach), RadiusOutside(radii.W, reach));
            rows.Box(box + new Vector4(-reach, -reach, reach * 2, reach * 2), default, corners,
                width, color, Snap);
            return;
        }
        float w = Math.Min(box.Z + 2 * reach, Math.Max(1, MathF.Round(width)));
        float h = Math.Min(box.W + 2 * reach, Math.Max(1, MathF.Round(width)));
        float left = box.X - reach, top = box.Y - reach, right = box.X + box.Z + reach, bottom = box.Y + box.W + reach;
        bool hasTop = (sides & BorderSides.Top) != 0, hasBottom = (sides & BorderSides.Bottom) != 0;
        if (hasTop) rows.Box(new(left, top, right - left, h), color, flags: Snap);
        if (hasBottom && bottom - top > h)
            rows.Box(new(left, Math.Max(top + h, bottom - h), right - left, Math.Min(h, bottom - top - h)), color, flags: Snap);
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

    private static float RadiusOutside(float radius, float reach) => radius > 0 ? radius + reach : 0;

    private static Vector4 At(ReadOnlySpan<ThemeStop> stops, Vector4 fallback, float at)
    {
        if (stops.IsEmpty) return fallback;
        if (at <= stops[0].Offset) return stops[0].Color;
        for (int i = 1; i < stops.Length; i++)
            if (at <= stops[i].Offset)
                return Tint(stops[i - 1].Color, stops[i].Color,
                    (at - stops[i - 1].Offset) / (stops[i].Offset - stops[i - 1].Offset));
        return stops[^1].Color;
    }
}
