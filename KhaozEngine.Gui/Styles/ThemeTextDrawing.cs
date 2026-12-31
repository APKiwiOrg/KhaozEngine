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
        ThemeTextLayout layout, ThemeTextAnchor anchor = ThemeTextAnchor.TopLeft, Color? color = null, int maxLines = int.MaxValue)
    {
        int row = assets.Styles.Row(style);
        Color ink = NamedInk(assets.Styles, box, assets.Styles.Table.Text(row));
        Draw(assets, row, color ?? ink, value, bounds + new Vector4(box.Move, 0, 0), layout, anchor, maxLines);
    }

    internal void Label(ThemeAssets assets, in ThemeBox box, string value, Vector4 bounds,
        ThemeTextLayout layout, ThemeTextAnchor anchor = ThemeTextAnchor.TopLeft, Color? color = null, int maxLines = int.MaxValue)
    {
        ThemeStyles styles = assets.Styles;
        ref readonly StyleLook from = ref styles.Look(box.Style, box.Blend.From);
        ref readonly StyleLook to = ref styles.Look(box.Style, box.Blend.To);
        int row = box.Blend.Current == box.Blend.To ? to.TextRow : from.TextRow;
        Vector4 ink = color is { } supplied ? supplied : Vector4.Lerp(from.Ink, to.Ink, box.Blend.Share);
        Draw(assets, row, ink, value, bounds + new Vector4(box.Move, 0, 0), layout, anchor, maxLines);
    }

    internal static Color NamedInk(ThemeStyles styles, in ThemeBox box, in TextLook look) =>
        box.Blend.Current == StyleState.Disabled ? styles.Look(box.Style, StyleState.Disabled).Ink : look.Color;

    private void Draw(ThemeAssets assets, int row, Vector4 ink, string value, Vector4 bounds, ThemeTextLayout layout,
        ThemeTextAnchor anchor, int maxLines)
    {
        if (bounds.Z <= 0 || bounds.W <= 0 || ink.W <= 0 || value.Length == 0) return;
        ref readonly TextLook look = ref assets.Styles.Table.Text(row);
        if (look.EndsWithDots)
        {
            double visibleLines = Math.Floor((double)bounds.W / ThemeTextFormat.LineHeight(look));
            maxLines = Math.Min(maxLines, (int)Math.Clamp(visibleLines, 1, int.MaxValue));
        }
        layout.Prepare(assets, row, value, bounds.Z, maxLines);
        if (layout.Lines.Count == 0) return;

        float factor = assets.Factor;
        Vector4 clip = ThemeTextFormat.Bounds(bounds, factor);
        float horizontal = ((int)anchor % 3) * 0.5f;
        float vertical = ((int)anchor / 3) * 0.5f;
        double top = bounds.Y + ((double)bounds.W - layout.Height) * vertical;
        NativeFont face = assets.Font(look.Font);
        CanvasTextOutline outline = ThemeTextFormat.Outline(look, factor, ink.W);
        rows.BeginClip(clip);
        CanvasTextLines lines = layout.Lines;
        for (int i = 0; i < lines.Count; i++)
        {
            float x = ThemeTextFormat.Pixels(clip.X + ((double)clip.Z - lines.Width(i)) * horizontal, 1);
            float baseline = (float)Math.Floor((top + (double)i * layout.LineHeight + layout.Baseline) * factor);
            float y = ThemeTextFormat.Pixels((double)baseline - layout.Ascent, 1);
            var position = new Vector2(x, y);
            lines.Record(rows, face, layout.Style, value, i, position, ink, outline,
                ThemeTextFormat.Shadow(look, factor, ink.W, position));
        }
        rows.EndClip();
    }
}
