using System;
using System.Numerics;
using KhaozEngine.App;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;
using KhaozEngine.Windowing;

namespace KhaozEngine.Gui;

/// <summary>A row with a picture, two lines, a value and room for a separate control.</summary>
public struct ListRow
{
    /// <summary>The caller's row bounds.</summary>
    public Rect Bounds { get; set; }
    /// <summary>The main label.</summary>
    public LocalizedText Name { get; set; }
    /// <summary>An optional second line.</summary>
    public LocalizedText Detail { get; set; }
    /// <summary>The right-aligned value.</summary>
    public LocalizedText Value { get; set; }
    /// <summary>The themed value text style, defaulting to text.number.</summary>
    public string? ValueStyleName { get; set; }
    /// <summary>The optional leading picture.</summary>
    public Texture2D? Picture { get; set; }
    /// <summary>The width reserved for a separate control at the right edge.</summary>
    public float ControlWidth { get; set; }
    /// <summary>The row style name, defaulting to list.row.</summary>
    public string? StyleName { get; set; }
    /// <summary>The window theme for measurements before drawing.</summary>
    public WindowTheme? Theme { get; set; }
    /// <summary>Whether the row is selected.</summary>
    public bool Selected { get; set; }
    /// <summary>Whether the row refuses input.</summary>
    public bool Disabled { get; set; }

    private WidgetPart _row, _detail, _value;
    private WidgetPointerState _pointer;
    private SpriteBatch? _batch;

    private readonly string Style => StyleName ?? "list.row";
    private readonly WindowTheme? LayoutTheme => _batch is null ? Theme is { Started: true } ? Theme : null : WidgetPaint.FindTheme(null, _batch);

    /// <summary>Measures the row height with its current theme and text.</summary>
    public readonly float MeasureHeight(SpriteFont fallback)
    {
        float height = (LayoutTheme?.PartFont(Style, ThemePass.Default) ?? fallback).LineHeight;
        if (Detail.Resolve().Length != 0) height += LayoutTheme?.Font("text.quiet").LineHeight ?? fallback.LineHeight;
        return WidgetMetrics.TryGet(LayoutTheme, Style, out var metrics) ? Math.Max(metrics.Minimum.Y, height + metrics.Vertical) : height + 8;
    }

    /// <summary>The part of the row reserved for a separate control.</summary>
    public readonly Rect ControlBounds
    {
        get
        {
            Rect inner = Interior(out _);
            float width = Math.Clamp(ControlWidth, 0, inner.Width);
            return new(inner.Right - width, inner.Y, width, inner.Height);
        }
    }

    /// <summary>Updates the row state and reports a tap on the row outside the reserved control.</summary>
    public bool Update(Pointer pointer)
    {
        pointer.BlockRegion(Bounds);
        Rect control = ControlBounds;
        Rect target = control.Width > 0 ? Bounds with { Width = Math.Max(0, control.X - Bounds.X) } : Bounds;
        _pointer = WidgetPointerState.Read(LayoutTheme, pointer, target);
        return !Disabled && pointer.IsTapIn(target);
    }

    /// <summary>Draws the row into the current sprite batch pass.</summary>
    public void Draw(SpriteBatch batch, Texture2D white, SpriteFont font)
    {
        _batch = batch;
        Rect inner = Interior(out float gap);
        float end = ControlBounds.Width > 0 ? ControlBounds.X - gap : inner.Right;
        Rect image = new(inner.X, inner.Y, Picture is null ? 0 : Math.Max(0, Math.Min(inner.Height, end - inner.X)), inner.Height);
        float start = image.Width > 0 ? image.Right + gap : inner.X;
        string name = Name.Resolve(), detail = Detail.Resolve(), value = Value.Resolve();
        if (WidgetPaint.TryOpen(batch, out var paint))
        {
            var state = WidgetPaint.State(!Disabled, paint.Pressed(_pointer), Selected, paint.Hovered(_pointer));
            var box = paint.Begin(Bounds, Style, state, ref _row);
            string valueStyle = ValueStyleName ?? "text.number";
            float valueWidth = paint.TextWidth(valueStyle, value);
            ContentRects(start, end, inner, gap, valueWidth, detail.Length != 0, out var label, out var note, out var number);
            if (Picture is { } picture) paint.ContentPicture(box, image, picture, new(0, 0, 1, 1), Color.White);
            paint.Label(box with { Content = label }, name, ref _row, ThemeTextAnchor.Left, endsWithDots: true);
            paint.Label(box, note, "text.quiet", detail, ref _detail, ThemeTextAnchor.Left);
            paint.Label(box, number, valueStyle, value, ref _value, ThemeTextAnchor.Right);
            paint.End(box);
            return;
        }

        GuiTheme theme = GuiTheme.Default;
        if (Selected) GuiDraw.Fill(batch, white, Bounds, theme.SelectionFill);
        ContentRects(start, end, inner, gap, font.Measure(value).X, detail.Length != 0,
            out var legacyLabel, out var legacyNote, out var legacyNumber);
        if (Picture is { } source && image.Width > 0) batch.Draw(source, image, Color.White);
        batch.SetScissor(Bounds);
        try
        {
            DrawText(batch, font, name, legacyLabel, Disabled ? theme.TextDisabled : theme.Text, GuiAlign.Left);
            DrawText(batch, font, detail, legacyNote, theme.TextMuted, GuiAlign.Left);
            DrawText(batch, font, value, legacyNumber, theme.Text, GuiAlign.Right);
        }
        finally { batch.ClearScissor(); }
    }

    private readonly Rect Interior(out float gap)
    {
        if (WidgetMetrics.TryGet(LayoutTheme, Style, out var metrics))
        {
            gap = metrics.Gap;
            if (metrics.HasPad) return metrics.Content(Bounds);
        }
        else gap = 4;
        return new(Bounds.X + 4, Bounds.Y + 4, Math.Max(0, Bounds.Width - 8), Math.Max(0, Bounds.Height - 8));
    }

    private static void ContentRects(float start, float end, Rect inner, float gap, float value, bool detail,
        out Rect label, out Rect note, out Rect number)
    {
        float available = Math.Max(0, end - start);
        float valueWidth = Math.Min(value, available);
        float textWidth = Math.Max(0, available - valueWidth - (valueWidth > 0 ? gap : 0));
        float line = detail ? inner.Height / 2 : inner.Height;
        label = new(start, inner.Y, textWidth, line);
        note = new(start, inner.Y + line, textWidth, inner.Height - line);
        number = new(end - valueWidth, inner.Y, valueWidth, inner.Height);
    }

    private static void DrawText(SpriteBatch batch, SpriteFont font, string text, Rect bounds, Vector4 ink, GuiAlign align)
    {
        if (text.Length == 0 || bounds.Width <= 0) return;
        batch.SetScissor(bounds);
        try { batch.DrawString(font, text, GuiDraw.AlignedTextPos(bounds, font.Measure(text), font.LineHeight, align), (Color)ink); }
        finally { batch.ClearScissor(); }
    }
}
