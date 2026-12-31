using System;
using System.Numerics;
using KhaozEngine.Render2D.Internal;
using static KhaozEngine.Gui.Styles.ThemeBoxPaint;

namespace KhaozEngine.Gui.Styles;

internal sealed class ThemeFillPaint(CanvasRows rows)
{
    internal void Draw(ThemeTable table, Vector4 box, Vector4 radii, ThemeFill from, ThemeFill to, float share)
    {
        ReadOnlySpan<ThemeStop> first = table.Stops(from.Stops), second = table.Stops(to.Stops);
        if (first.IsEmpty && second.IsEmpty)
        {
            Plain(box, radii, Tint(from.Color, to.Color, share));
            return;
        }

        if (share <= 0 || share >= 1 || from == to)
        {
            bool useFirst = share <= 0;
            Paint(box, radii, useFirst ? from : to, useFirst ? first : second, 1);
            return;
        }

        if (first.IsEmpty || second.IsEmpty || from.Kind == to.Kind)
        {
            Span<CanvasGradientStop> stops = stackalloc CanvasGradientStop[ThemeLimits.GradientStops];
            int count = Merge(stops, first, second, from, to, share);
            if (count != 0)
            {
                Gradient(box, radii, first.IsEmpty ? to.Kind : from.Kind, stops[..count]);
                return;
            }
        }

        bool opaque = Opaque(from.Color, first) && Opaque(to.Color, second);
        Paint(box, radii, from, first, opaque ? 1 : 1 - share);
        Paint(box, radii, to, second, share);
    }

    private static int Merge(Span<CanvasGradientStop> stops, ReadOnlySpan<ThemeStop> first, ReadOnlySpan<ThemeStop> second,
        ThemeFill from, ThemeFill to, float share)
    {
        int i = 0, j = 0, count = 0;
        while (i < first.Length || j < second.Length)
        {
            if (count == stops.Length) return 0;
            float x = i < first.Length ? first[i].Offset : float.PositiveInfinity;
            float y = j < second.Length ? second[j].Offset : float.PositiveInfinity;
            float at = Math.Min(x, y);
            Vector4 a = At(first, from.Color, i, at), b = At(second, to.Color, j, at);
            Vector4 color = from.Kind == FillKind.None || to.Kind == FillKind.None
                ? Tint(a, b, share)
                : Vector4.Lerp(a, b, share);
            stops[count++] = new(at, color);
            if (at == x) i++;
            if (at == y) j++;
        }
        return count;
    }

    private static Vector4 At(ReadOnlySpan<ThemeStop> stops, Vector4 fallback, int next, float at)
    {
        if (stops.IsEmpty) return fallback;
        if (next == 0) return stops[0].Color;
        if (next == stops.Length) return stops[^1].Color;
        return Vector4.Lerp(stops[next - 1].Color, stops[next].Color,
            (at - stops[next - 1].Offset) / (stops[next].Offset - stops[next - 1].Offset));
    }

    private static bool Opaque(Vector4 color, ReadOnlySpan<ThemeStop> stops)
    {
        if (stops.IsEmpty) return color.W == 1;
        foreach (ThemeStop stop in stops)
            if (((Vector4)stop.Color).W != 1) return false;
        return true;
    }

    private void Paint(Vector4 box, Vector4 radii, ThemeFill fill, ReadOnlySpan<ThemeStop> source, float opacity)
    {
        if (source.IsEmpty)
        {
            Plain(box, radii, WithAlpha(fill.Color, opacity));
            return;
        }

        Span<CanvasGradientStop> stops = stackalloc CanvasGradientStop[source.Length];
        for (int i = 0; i < stops.Length; i++)
            stops[i] = new(source[i].Offset, WithAlpha(source[i].Color, opacity));
        Gradient(box, radii, fill.Kind, stops);
    }

    private void Plain(Vector4 box, Vector4 radii, Vector4 color)
    {
        if (color.W > 0) rows.Box(box, color, radii, flags: CanvasRows.Snap);
    }

    private void Gradient(Vector4 box, Vector4 radii, FillKind kind, ReadOnlySpan<CanvasGradientStop> stops)
    {
        Vector4 geometry = kind switch
        {
            FillKind.FromCentre => new(box.X + box.Z * 0.5f, box.Y + box.W * 0.5f, box.Z * 0.5f, box.W * 0.5f),
            FillKind.FromLeft => new(box.X, box.Y, box.Z, 0),
            _ => new(box.X, box.Y, 0, box.W),
        };
        uint fill = rows.Tables.Gradient(geometry, stops, radial: kind == FillKind.FromCentre);
        rows.Box(box, default, radii, flags: CanvasRows.Snap, fill: fill);
    }
}
