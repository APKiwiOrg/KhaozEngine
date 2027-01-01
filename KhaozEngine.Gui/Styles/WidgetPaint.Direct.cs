using System;
using System.Numerics;
using KhaozEngine.Primitives;

namespace KhaozEngine.Gui.Styles;

internal readonly partial struct WidgetPaint
{
    internal void Box(Rect bounds, string style, ThemeBlend blend, bool focus, float opacity)
    {
        ThemeDrawing boxes = _frame.Paint.Boxes;
        var part = boxes.BeginBox(_frame.Units(bounds), _frame.Assets.Styles.Style(style), blend,
            focus, window: false, float.IsFinite(opacity) ? Math.Clamp(opacity, 0, 1) : 0);
        boxes.EndBox(part, _batch.CanvasClipBounds);
    }

    internal Vector4 TextInk(string style, float opacity) =>
        ThemeBoxPaint.WithAlpha(_frame.Assets.Styles.Look(_frame.Assets.Styles.Text(style)).Color, opacity);

    internal float TextWidth(string style, string value) =>
        _frame.Paint.Text.Measure(_frame.Assets, _frame.Assets.Styles.Text(style), value, float.PositiveInfinity,
            _frame.Paint.DirectText, maxLines: 1).X * PassUnits.X;

    internal void Text(Rect bounds, string style, string value, ThemeTextAnchor anchor, Color? color = null) =>
        _frame.Paint.Text.Text(_frame.Assets, _frame.Assets.Styles.Text(style), value, _frame.Units(bounds),
            _frame.Paint.DirectText, anchor, color, maxLines: 1);

    internal void Label(in WidgetBox box, Rect bounds, string style, string value, ThemeTextAnchor anchor,
        float scale, Color? color = null) =>
        _frame.Paint.Text.Text(_frame.Assets, box.Draw, _frame.Assets.Styles.Text(style), value, _frame.Units(bounds),
            _frame.Paint.DirectText, anchor, color, maxLines: 1, scale: scale);

    internal void Label(in WidgetBox box, Rect bounds, string style, string value, ref WidgetPart part,
        ThemeTextAnchor anchor, Color? color = null, bool wrap = false) =>
        _frame.Paint.Text.Text(_frame.Assets, box.Draw, _frame.Assets.Styles.Text(style), value, _frame.Units(bounds),
            part.Layout, anchor, color, maxLines: wrap ? int.MaxValue : 1, wrap: wrap);

    internal bool DirectIcon(Rect bounds, string name, GuiAlign align, Color? color)
    {
        float side = MathF.Min(bounds.Width, bounds.Height);
        float offset = align switch
        {
            GuiAlign.Left => 0,
            GuiAlign.Right => bounds.Width - side,
            _ => (bounds.Width - side) / 2,
        };
        Rect icon = new(bounds.X + offset, bounds.Y, side, bounds.Height);
        return Icon(IconBox("text"), name, icon, ink: color);
    }
}
