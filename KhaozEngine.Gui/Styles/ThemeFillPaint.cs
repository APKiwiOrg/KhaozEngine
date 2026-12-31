using System;
using System.Numerics;
using KhaozEngine.Render2D.Internal;

namespace KhaozEngine.Gui.Styles;

internal sealed class ThemeFillPaint(CanvasRows rows)
{
    internal void Draw(ThemeTable table, Vector4 box, Vector4 radii, ThemeFill from, ThemeFill to, float share, float opacity)
    {
        if (share <= 0 || from == to)
            Paint(table, box, radii, from, opacity);
        else if (share >= 1)
            Paint(table, box, radii, to, opacity);
        else
            rows.BoxMix(box, radii, ThemeBoxPaint.WithAlpha(from.Color, opacity), ThemeBoxPaint.WithAlpha(to.Color, opacity),
                TableFill(table, box, from, opacity), TableFill(table, box, to, opacity), share);
    }

    private void Paint(ThemeTable table, Vector4 box, Vector4 radii, ThemeFill fill, float opacity)
    {
        if (fill.Kind != FillKind.None)
            rows.Box(box, ThemeBoxPaint.WithAlpha(fill.Color, opacity), radii, flags: CanvasRows.Snap, fill: TableFill(table, box, fill, opacity));
    }

    private uint TableFill(ThemeTable table, Vector4 box, ThemeFill fill, float opacity)
    {
        ReadOnlySpan<ThemeStop> source = table.Stops(fill.Stops);
        if (source.IsEmpty) return 0;
        Span<CanvasGradientStop> stops = stackalloc CanvasGradientStop[8];
        for (int i = 0; i < source.Length; i++) stops[i] = new(source[i].Offset, ThemeBoxPaint.WithAlpha(source[i].Color, opacity));
        Vector4 geometry = fill.Kind switch
        {
            FillKind.FromCentre => new(box.X + box.Z * 0.5f, box.Y + box.W * 0.5f, box.Z * 0.5f, box.W * 0.5f),
            FillKind.FromLeft => new(box.X, box.Y, box.Z, 0),
            _ => new(box.X, box.Y, 0, box.W),
        };
        return rows.Tables.Gradient(geometry, stops[..source.Length], radial: fill.Kind == FillKind.FromCentre);
    }
}
