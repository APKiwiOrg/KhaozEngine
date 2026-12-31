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

    private string MenuStyle => StyleName ?? "menu";
    private string RowStyle => RowStyleName ?? "menu.row";
    private string TitleStyle => TitleStyleName ?? "menu.title";
    private ITextMeasurer TitleMeasure => WidgetPaint.PartFont(_titleSpriteFont, _themeBatch, TitleStyle) ?? _titleMeasure;
    private ITextMeasurer BodyMeasure => WidgetPaint.PartFont(_bodySpriteFont, _themeBatch, RowStyle) ?? _bodyMeasure;

    private ContextMenuMetrics MenuMetrics()
    {
        var metrics = Metrics;
        if (!WidgetMetrics.TryGet(_bodySpriteFont, _themeBatch, MenuStyle, out var menu)) return metrics;
        WidgetMetrics.TryGet(_bodySpriteFont, _themeBatch, RowStyle, out var row);
        if (metrics.PadX == 10 && (menu.HasPad || row.HasPad)) metrics.PadX = MathF.Max(menu.PadX, row.PadX);
        if (metrics.RowPadY == 4) metrics.RowPadY = MathF.Max(row.HasPad ? row.PadY : metrics.RowPadY, (row.Minimum.Y - BodyMeasure.LineHeight) / 2);
        if (metrics.TitleGap == 5) metrics.TitleGap = menu.Gap;
        if (metrics.DetailGap == 16) metrics.DetailGap = MathF.Max(menu.Gap, row.Gap);
        return metrics;
    }

    private void DrawThemed(WidgetPaint paint)
    {
        if (_themeRows.Length < _entries.Count) Array.Resize(ref _themeRows, _entries.Count);
        ContextMenuMetrics metrics = MenuMetrics();
        var titleFont = (SpriteFont)TitleMeasure;
        var font = (SpriteFont)BodyMeasure;
        Rect bounds = Bounds;
        paint.BeginWindow(bounds);
        var body = paint.Begin(bounds, MenuStyle, StyleState.Rest, ref _themeMenu, window: true);
        Rect heading = new(bounds.X, bounds.Y, bounds.Width, TitleBandHeight(titleFont, metrics));
        var title = paint.Begin(heading, TitleStyle, StyleState.Rest, ref _themeTitle);
        Rect titleText = new(heading.X + metrics.PadX, heading.Y, MathF.Max(0, heading.Width - metrics.PadX * 2), heading.Height);
        Vector4? ink = WidgetPaint.CallerColor(TitleColor, GuiTheme.Default.TextMuted);
        paint.Line(titleFont, _title, new(titleText.X, titleText.Y + (titleText.Height - titleFont.LineHeight) / 2), paint.Ink(title, ink), 1);
        paint.End(title);
        paint.BeginClip(bounds);
        for (int i = 0; i < _entries.Count; i++)
        {
            var entry = _entries[i];
            bool hovered = i == HoverIndex;
            var row = paint.Begin(RowBounds(bounds, titleFont, font, i, metrics), RowStyle,
                WidgetPaint.State(entry.Enabled, hovered && _pressRow, hovered: hovered), ref _themeRows[i]);
            PaintEntry(paint, row, font, entry, metrics);
            paint.End(row);
        }
        paint.EndClip();
        paint.End(body);
        paint.EndWindow();
    }

    private void PaintEntry(WidgetPaint paint, WidgetBox row, SpriteFont font, ContextMenuEntry entry, ContextMenuMetrics metrics)
    {
        Rect bounds = row.Bounds;
        float x = bounds.X + metrics.PadX;
        float y = bounds.Y + (bounds.Height - font.LineHeight) / 2;
        Vector4? ink = entry.Enabled ? entry.LabelColor ?? WidgetPaint.CallerColor(TextColor, GuiTheme.Default.Text) : null;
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
            Vector4? detail = entry.Enabled ? entry.DetailColor ?? WidgetPaint.CallerColor(DetailColor, GuiTheme.Default.TextMuted) : null;
            float right = bounds.Right - metrics.PadX - font.Measure(entry.RightDetail).X;
            paint.Line(font, entry.RightDetail, new(right, y), paint.Ink(row, detail), 1);
        }
    }
}
