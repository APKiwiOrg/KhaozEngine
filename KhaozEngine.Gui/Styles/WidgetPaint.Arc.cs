using System;
using System.Numerics;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D.Internal;

namespace KhaozEngine.Gui.Styles;

internal readonly partial struct WidgetPaint
{
    internal Vector4 Arc(Vector2 center, float inner, float outer, float start, float sweep, string name,
        StyleState state, ref WidgetPart part)
    {
        ThemeStyles styles = _frame.Assets.Styles;
        StyleNumber style = styles.Style(name);
        var theme = (WindowTheme)_batch.FrameTheme!;
        ThemeBlend blend = part.Transition.Advance(state, theme.SnapControls ? 0 : styles.Look(style, state).Change, theme.Clock);
        ref readonly StyleLook from = ref styles.Look(style, blend.From);
        ref readonly StyleLook to = ref styles.Look(style, blend.To);
        Vector4 ink = ThemeInk.Blend(from.Ink, to.Ink, blend.Share);
        if (!(outer > inner && sweep > 0)) return ink;

        CanvasRows rows = _frame.Paint.Rows;
        Vector2 scale = _frame.Space.Scale;
        float factor = _frame.Assets.DrawingFactor;
        Vector2 at = Pixels(center);
        rows.BeginTransform(Matrix3x2.CreateScale(1, scale.Y / scale.X) * Matrix3x2.CreateTranslation(at));
        float low = inner * scale.X, high = outer * scale.X;
        Vector4 shape = new(low, high, start, sweep);
        ref readonly StyleLook current = ref styles.Look(style, blend.Current);
        Vector4 fill = ThemeBoxPaint.Tint(ArcFill(styles.Table, from), ArcFill(styles.Table, to), blend.Share);
        uint gradient = _frame.Paint.ArcFill.TableFill(styles.Table, new(-high, -high, high * 2, high * 2), current.Fill, 1, null);
        if (fill.W > 0 || gradient != 0)
            rows.Arc(Vector2.Zero, shape, fill, gradient);

        float border = Math.Clamp(ThemeBoxPaint.Lerp(from.Border.Width, to.Border.Width, blend.Share) * factor, 0, (high - low) / 2);
        Vector4 edge = ThemeBoxPaint.Tint(from.Border.Color, to.Border.Color, blend.Share);
        if (border > 0 && edge.W > 0)
        {
            rows.Arc(Vector2.Zero, new(high - border, high, start, sweep), edge);
            if (low > 0) rows.Arc(Vector2.Zero, new(low, low + border, start, sweep), edge);
        }

        foreach (ref readonly var light in styles.Table.Pictures(current.Light))
        {
            float strength = light.Opacity * current.Pulse.Strength(theme.Clock, theme.Steady);
            Vector4 tone = _frame.Assets.Atlas.Image(light.Picture).Tone;
            if (strength > 0 && tone.W > 0)
                rows.Arc(Vector2.Zero, shape, ThemeBoxPaint.WithAlpha(tone, strength), flags: CanvasRows.Additive);
        }
        rows.EndTransform();
        return ink;
    }

    private Vector4 ArcFill(ThemeTable table, in StyleLook look)
    {
        if (look.Fill.Kind != FillKind.None) return look.Fill.Color;
        Vector4 color = default;
        foreach (ref readonly var picture in table.Pictures(look.Picture))
        {
            Vector4 tone = _frame.Assets.Atlas.Image(picture.Picture).Tone;
            if (tone.W > 0) color = ThemeBoxPaint.WithAlpha(tone, picture.Opacity);
        }
        return color;
    }
}
