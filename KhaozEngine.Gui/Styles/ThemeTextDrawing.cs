using System;
using System.Numerics;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D.Internal;

namespace KhaozEngine.Gui.Styles;

internal enum ThemeTextAnchor
{
    TopLeft,
    Top,
    TopRight,
    Left,
    Centre,
    Right,
    BottomLeft,
    Bottom,
    BottomRight,
}

internal sealed class ThemeTextDrawing(CanvasRows rows)
{
    internal Vector2 Measure(ThemeAssets assets, TextNumber style, string value, float width, ThemeTextLayout layout,
        int maxLines = int.MaxValue)
    {
        layout.Prepare(assets, assets.Styles.Row(style), value, width, maxLines);
        return layout.Size;
    }

    internal void Text(ThemeAssets assets, TextNumber style, string value, Vector4 bounds, ThemeTextLayout layout,
        ThemeTextAnchor anchor = ThemeTextAnchor.TopLeft, Color? color = null, int maxLines = int.MaxValue)
    {
        int row = assets.Styles.Row(style);
        Draw(assets, row, color ?? assets.Styles.Table.Text(row).Color, value, bounds, layout, anchor, maxLines);
    }

    internal void Text(ThemeAssets assets, in ThemeBox box, TextNumber style, string value, Vector4 bounds,
        ThemeTextLayout layout, ThemeTextAnchor anchor = ThemeTextAnchor.TopLeft, Color? color = null, int maxLines = int.MaxValue, float scale = 1)
    {
        int row = assets.Styles.Row(style);
        Vector4 ink = NamedInk(assets.Styles, box, assets.Styles.Table.Text(row));
        Draw(assets, row, ThemeBoxPaint.WithAlpha(color is { } supplied ? supplied : ink, box.Opacity),
            value, bounds + new Vector4(box.Move, 0, 0), layout, anchor, maxLines, scale: scale);
    }

    internal void Label(ThemeAssets assets, in ThemeBox box, string value, Vector4 bounds,
        ThemeTextLayout layout, ThemeTextAnchor anchor = ThemeTextAnchor.TopLeft, Color? color = null, int maxLines = int.MaxValue,
        bool? wrap = null, float scale = 1, bool stableMetrics = false, bool endsWithDots = false)
    {
        ThemeStyles styles = assets.Styles;
        ref readonly StyleLook from = ref styles.Look(box.Style, box.Blend.From);
        ref readonly StyleLook to = ref styles.Look(box.Style, box.Blend.To);
        int row = stableMetrics ? styles.Look(box.Style, StyleState.Rest).TextRow :
            box.Blend.Current == box.Blend.To ? to.TextRow : from.TextRow;
        Vector4 ink = color is { } supplied ? supplied : ThemeInk.Blend(from.Ink, to.Ink, box.Blend.Share);
        Draw(assets, row, ThemeBoxPaint.WithAlpha(ink, box.Opacity), value, bounds + new Vector4(box.Move, 0, 0),
            layout, anchor, maxLines, wrap, scale, keepSpaces: stableMetrics, endsWithDots: endsWithDots);
    }

    internal static Vector4 NamedInk(ThemeStyles styles, in ThemeBox box, in TextLook look)
    {
        Vector4 Endpoint(StyleNumber style, StyleState state, Color color) =>
            state == StyleState.Disabled ? styles.Look(style, state).Ink : color;

        return ThemeInk.Blend(Endpoint(box.Style, box.Blend.From, look.Color),
            Endpoint(box.Style, box.Blend.To, look.Color), box.Blend.Share);
    }

    private void Draw(ThemeAssets assets, int row, Vector4 ink, string value, Vector4 bounds, ThemeTextLayout layout,
        ThemeTextAnchor anchor, int maxLines, bool? wrap = null, float scale = 1, bool keepSpaces = false, bool endsWithDots = false)
    {
        if (bounds.Z <= 0 || bounds.W <= 0 || ink.W <= 0 || value.Length == 0 || !float.IsFinite(scale) || scale <= 0) return;
        ref readonly TextLook look = ref assets.Styles.Table.Text(row);
        layout = layout.ForDrawing(assets, row, value, bounds.Z, bounds.W, maxLines, wrap, scale, keepSpaces, endsWithDots);
        if (layout.Lines.Count == 0) return;

        float factor = assets.DrawingFactor;
        Vector4 clip = ThemeTextFormat.Bounds(bounds, factor);
        float horizontal = ((int)anchor % 3) * 0.5f;
        float vertical = ((int)anchor / 3) * 0.5f;
        double top = bounds.Y + ((double)bounds.W - layout.Height) * vertical;
        NativeFont face = assets.Font(look.Font);
        CanvasTextOutline outline = ThemeTextFormat.Outline(look, factor * scale, ink.W);
        rows.BeginClip(clip);
        CanvasTextLines lines = layout.Lines;
        for (int i = 0; i < lines.Count; i++)
        {
            double clearance = (double)clip.Z - lines.Width(i);
            if (keepSpaces) clearance = Math.Max(0, clearance);
            float x = ThemeTextFormat.Pixels(clip.X + clearance * horizontal, 1);
            float baseline = ThemeTextFormat.BaselineAt(top, (double)i * layout.LineHeight + layout.Baseline, factor);
            float y = ThemeTextFormat.Pixels((double)baseline - layout.Ascent, 1);
            var position = new Vector2(x, y);
            lines.Record(rows, face, layout.Style, value, i, position, ink, outline,
                ThemeTextFormat.Shadows(look, factor * scale, ink.W, position));
        }
        rows.EndClip();
    }
}
