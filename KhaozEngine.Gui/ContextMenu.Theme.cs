using System;
using System.Numerics;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;

namespace KhaozEngine.Gui;

public sealed partial class ContextMenu
{
    /// <summary>The menu style name in the canvas theme, defaulting to menu.</summary>
    public string? StyleName { get; set; }

    /// <summary>The menu row style name in the canvas theme, defaulting to menu.row.</summary>
    public string? RowStyleName { get; set; }

    /// <summary>The heading style name in the canvas theme, defaulting to menu.title.</summary>
    public string? TitleStyleName { get; set; }

    private SpriteBatch? _themeBatch;
    private WidgetPart _themeMenu, _themeTitle;
    private WidgetPart[] _themeRows = [];
    private bool _pressRow;
    private WidgetFrameState _themeUpdate;
    private readonly GuiTheme _initialTheme = GuiTheme.Default;

    private string MenuStyle => StyleName ?? "menu";
    private string RowStyle => RowStyleName ?? "menu.row";
    private string TitleStyle => TitleStyleName ?? "menu.title";
    private ITextMeasurer TitleMeasure => WidgetPaint.PartFont(_titleSpriteFont, _themeBatch, TitleStyle) ?? _titleMeasure;
    private ITextMeasurer BodyMeasure => WidgetPaint.PartFont(_bodySpriteFont, _themeBatch, RowStyle) ?? _bodyMeasure;

    private readonly record struct MenuLayout(Rect Bounds, Vector4 Pad, Vector4 RowPad, float TitleHeight,
        float TitleGap, float RowHeight, float RowGap, float DetailGap)
    {
        internal Rect Heading => new(Bounds.X + Pad.X, Bounds.Y + Pad.Y, Bounds.Width - Pad.X - Pad.Z, TitleHeight);

        internal Rect Row(int index) =>
            new(Heading.X, Heading.Bottom + TitleGap + index * (RowHeight + RowGap), Heading.Width, RowHeight);
    }

    private MenuLayout ResolveLayout(ITextMeasurer titleFont, ITextMeasurer bodyFont)
    {
        ContextMenuMetrics m = Metrics;
        if (!WidgetMetrics.TryGet(_bodySpriteFont, _themeBatch, MenuStyle, out var menu))
        {
            Rect bounds = ComputeBounds(titleFont, _title, bodyFont, _entries, _point, Viewport, m);
            return new(bounds, default, new(m.PadX, m.RowPadY, m.PadX, m.RowPadY),
                TitleBandHeight(titleFont, m), 0, RowHeight(bodyFont, m), 0, m.DetailGap);
        }

        WidgetMetrics.TryGet(_bodySpriteFont, _themeBatch, RowStyle, out var row);
        Vector4 pad = menu.HasPad ? menu.Pad : default;
        Vector4 rowPad = row.HasPad ? row.Pad : new(m.PadX, m.RowPadY, m.PadX, m.RowPadY);
        if (m.PadX != 10) rowPad = rowPad with { X = m.PadX, Z = m.PadX };
        if (m.RowPadY != 4) rowPad = rowPad with { Y = m.RowPadY, W = m.RowPadY };
        float detail = m.DetailGap == 16 ? row.Gap : m.DetailGap;
        float titleGap = m.TitleGap == 5 ? menu.Gap : m.TitleGap;
        float width = titleFont.Measure(_title).X;
        foreach (var entry in _entries)
        {
            float entryWidth = MeasureLabel(bodyFont, entry);
            if (!string.IsNullOrEmpty(entry.RightDetail)) entryWidth += detail + bodyFont.Measure(entry.RightDetail).X;
            width = MathF.Max(width, entryWidth);
        }
        float titleHeight = titleFont.LineHeight + rowPad.Y + rowPad.W;
        float rowHeight = MathF.Max(row.Minimum.Y, bodyFont.LineHeight + rowPad.Y + rowPad.W);
        float height = pad.Y + titleHeight + titleGap + _entries.Count * rowHeight + Math.Max(0, _entries.Count - 1) * menu.Gap + pad.W;
        Rect box = PlaceMenu(MathF.Max(menu.Minimum.X, width + pad.X + pad.Z + rowPad.X + rowPad.Z),
            MathF.Max(height, menu.Minimum.Y), _point, Viewport, m.Margin);
        return new(box, pad, rowPad, titleHeight, titleGap, rowHeight, menu.Gap, detail);
    }

    private void DrawThemed(WidgetPaint paint)
    {
        if (_themeRows.Length < _entries.Count) Array.Resize(ref _themeRows, _entries.Count);
        var titleFont = (SpriteFont)TitleMeasure;
        var font = (SpriteFont)BodyMeasure;
        var layout = ResolveLayout(titleFont, font);
        Rect bounds = layout.Bounds;
        paint.BeginWindow(bounds);
        var body = paint.Begin(bounds, MenuStyle, StyleState.Rest, ref _themeMenu, window: true);
        Rect heading = layout.Heading;
        var title = paint.Begin(heading, TitleStyle, StyleState.Rest, ref _themeTitle);
        Rect titleText = new(heading.X + layout.RowPad.X, heading.Y, heading.Width - layout.RowPad.X - layout.RowPad.Z, heading.Height);
        Vector4? ink = WidgetPaint.CallerColor(TitleColor, _initialTheme.TextMuted);
        paint.Line(titleFont, _title, new(titleText.X, titleText.Y + (titleText.Height - titleFont.LineHeight) / 2), paint.Ink(title, ink), 1);
        paint.End(title);
        paint.BeginClip(bounds);
        for (int i = 0; i < _entries.Count; i++)
        {
            var entry = _entries[i];
            bool hovered = i == HoverIndex && paint.Current(_themeUpdate);
            var row = paint.Begin(layout.Row(i), RowStyle,
                WidgetPaint.State(entry.Enabled, hovered && _pressRow, hovered: hovered), ref _themeRows[i]);
            PaintEntry(paint, row, font, entry, layout.RowPad);
            paint.End(row);
        }
        paint.EndClip();
        paint.End(body);
        paint.EndWindow();
    }

    private void PaintEntry(WidgetPaint paint, WidgetBox row, SpriteFont font, ContextMenuEntry entry, Vector4 pad)
    {
        Rect bounds = row.Bounds;
        float x = bounds.X + pad.X;
        float y = bounds.Y + (bounds.Height - font.LineHeight + pad.Y - pad.W) / 2;
        Vector4? ink = entry.Enabled ? entry.LabelColor ?? WidgetPaint.CallerColor(TextColor, _initialTheme.Text) : null;
        if (entry.LabelSegments is { } segments)
        {
            for (int i = 0; i < segments.Count; i++)
            {
                var segment = segments[i];
                string text = segment.Content.Resolve();
                paint.Line(font, text, new(x, y), paint.Ink(row, entry.Enabled ? segment.Color ?? ink : null), 1);
                x += font.Measure(text).X;
            }
        }
        else
            paint.Line(font, entry.Label ?? "", new(x, y), paint.Ink(row, ink), 1);

        if (!string.IsNullOrEmpty(entry.RightDetail))
        {
            Vector4? detail = entry.Enabled ? entry.DetailColor ?? WidgetPaint.CallerColor(DetailColor, _initialTheme.TextMuted) : null;
            float right = bounds.Right - pad.Z - font.Measure(entry.RightDetail).X;
            paint.Line(font, entry.RightDetail, new(right, y), paint.Ink(row, detail), 1);
        }
    }
}
