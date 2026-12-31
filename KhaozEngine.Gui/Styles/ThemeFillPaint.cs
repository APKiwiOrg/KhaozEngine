using System;
using System.Numerics;
using KhaozEngine.Render2D.Internal;

namespace KhaozEngine.Gui.Styles;

internal sealed class ThemeFillPaint(CanvasRows rows)
{
    internal void Draw(ThemeTable table, Vector4 box, Vector4 radii, ThemeFill from, ThemeFill to, float share, float opacity, Vector4? tint = null)
    {
        if (share <= 0 || from == to)
            Paint(table, box, radii, from, opacity, tint);
        else if (share >= 1)
            Paint(table, box, radii, to, opacity, tint);
        else
            rows.BoxMix(box, radii, Ink(from, opacity, tint), Ink(to, opacity, tint),
                TableFill(table, box, from, opacity, tint), TableFill(table, box, to, opacity, tint), share);
    }

    private void Paint(ThemeTable table, Vector4 box, Vector4 radii, ThemeFill fill, float opacity, Vector4? tint)
    {
        if (fill.Kind != FillKind.None || tint.HasValue)
            rows.Box(box, Ink(fill, opacity, tint), radii, flags: CanvasRows.Snap, fill: TableFill(table, box, fill, opacity, tint));
    }

    private static Vector4 Ink(ThemeFill fill, float opacity, Vector4? tint) =>
        ThemeBoxPaint.WithAlpha(fill.Kind is FillKind.None or FillKind.Plain && tint is { } color ? color : (Vector4)fill.Color, opacity);

    internal uint TableFill(ThemeTable table, Vector4 box, ThemeFill fill, float opacity, Vector4? tint)
    {
        ReadOnlySpan<ThemeStop> source = table.Stops(fill.Stops);
        if (source.IsEmpty) return 0;
        Span<CanvasGradientStop> stops = stackalloc CanvasGradientStop[8];
        for (int i = 0; i < source.Length; i++) stops[i] = new(source[i].Offset, ThemeBoxPaint.WithAlpha((Vector4)source[i].Color * (tint ?? Vector4.One), opacity));
        Vector4 geometry = fill.Kind switch
        {
            FillKind.FromCentre => new(box.X + box.Z * 0.5f, box.Y + box.W * 0.5f, box.Z * 0.5f, box.W * 0.5f),
            FillKind.FromLeft => new(box.X, box.Y, box.Z, 0),
            _ => new(box.X, box.Y, 0, box.W),
        };
        return rows.Tables.Gradient(geometry, stops[..source.Length], radial: fill.Kind == FillKind.FromCentre);
    }
}
