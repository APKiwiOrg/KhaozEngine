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

    internal void DirectLabel(Rect bounds, string style, StyleState state, string text, ThemeTextAnchor anchor)
    {
        ThemeAssets assets = _frame.Assets;
        var box = IconBox(style);
        var draw = box.Draw with { Blend = ThemeBlend.At(state) };
        _frame.Paint.Text.Label(assets, draw, text, _frame.Units(bounds), _frame.Paint.DirectText, anchor, maxLines: 1);
    }

    internal void ContentPicture(in WidgetBox box, Rect bounds, KhaozEngine.Render2D.Texture2D texture, Vector4 source, Color tint)
    {
        if (bounds.Width > 0 && bounds.Height > 0 && tint.A > 0)
            _frame.Paint.Boxes.Content(box.Draw, texture.Handle, _frame.Units(bounds), source, linear: true, tint: tint);
    }

    internal Rect Key(Vector2 position, string text)
    {
        var assets = _frame.Assets;
        int row = assets.Styles.Look(assets.Styles.Style("keycap"), StyleState.Rest).TextRow;
        var layout = _frame.Paint.DirectText;
        layout.Prepare(assets, row, text, float.PositiveInfinity, 1, wrap: false, keepSpaces: true);
        var metrics = WidgetMetrics.Read(_frame.Assets.Styles, "keycap", PassUnits);
        float padX = metrics.HasPad ? metrics.Horizontal : 12;
        float padY = metrics.HasPad ? metrics.Vertical : 6;
        var bounds = new Rect(position.X, position.Y, MathF.Max(metrics.Minimum.X, layout.Size.X * PassUnits.X + padX),
            MathF.Max(metrics.Minimum.Y, layout.Height * PassUnits.Y + padY));
        WidgetPart part = default;
        var box = Begin(bounds, "keycap", StyleState.Rest, ref part, padX: 6, padY: 3);
        _frame.Paint.Text.Label(assets, box.Draw, text, _frame.Units(box.Content), layout, ThemeTextAnchor.Centre, maxLines: 1);
        End(box);
        return bounds;
    }

    internal double Milliseconds => ((WindowTheme)_batch.FrameTheme!).Clock;

    internal float ChangeMilliseconds(string style) =>
        _frame.Assets.Styles.Look(_frame.Assets.Styles.Style(style), StyleState.Rest).Change;

    internal Vector4 TextInk(string style, float opacity) =>
        ThemeBoxPaint.WithAlpha(_frame.Assets.Styles.Look(_frame.Assets.Styles.Text(style)).Color, opacity);

    internal float HorizontalUnit => PassUnits.X;
    internal float VerticalUnit => PassUnits.Y;
    internal float TextUnits(string style) => _frame.Assets.Styles.Look(_frame.Assets.Styles.Text(style)).Size;
    internal Vector4 HintInk(in WidgetBox box) =>
        _frame.Assets.Styles.HintInk(box.Draw.Blend.Current) ?? Ink(box) with { W = 0.65f };

    internal float TextWidth(string style, string value) => TextSize(style, value).X;

    internal Vector2 TextSize(string style, string value) =>
        _frame.Paint.Text.Measure(_frame.Assets, _frame.Assets.Styles.Text(style), value, float.PositiveInfinity,
            _frame.Paint.DirectText, maxLines: 1) * PassUnits;

    internal WidgetMetrics Metrics(string style) => WidgetMetrics.Read(_frame.Assets.Styles, style, PassUnits);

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
