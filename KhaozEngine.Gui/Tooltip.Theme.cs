using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;

namespace KhaozEngine.Gui;

public sealed partial class Tooltip
{
    /// <summary>The tooltip style name in the canvas theme, defaulting to tooltip.</summary>
    public string? StyleName { get; set; }

    /// <summary>The title text style name in the canvas theme, defaulting to tooltip.title.</summary>
    public string? TitleStyleName { get; set; }

    /// <summary>The divider style name in the canvas theme, defaulting to tooltip.divider.</summary>
    public string? DividerStyleName { get; set; }

    private readonly record struct LayoutKey(SpriteFont Title, SpriteFont Body, int TitleRevision, int BodyRevision,
        string TitleText, string RightText, int LinesRevision, float Width, float Scale, Vector2 Minimum, Vector4 Pads, Vector2 Gaps);

    private SpriteBatch? _themeBatch;
    private int _linesRevision;
    private LayoutKey _layoutKey;
    private TooltipBodyLayout? _themeBody;
    private Vector2 _themeSize;

    private bool BodyChanged(IReadOnlyList<TooltipLine> lines)
    {
        if (lines.Count != _lines.Count) return true;
        for (int i = 0; i < lines.Count; i++)
            if (lines[i] != _lines[i]) return true;
        return false;
    }
    private WidgetPart _themeBox, _themeDivider;
    private string BodyStyle => StyleName ?? "tooltip";
    private SpriteFont TitleFace => WidgetPaint.TextFont(_titleFont, _themeBatch, TitleStyleName ?? "tooltip.title")!;
    private SpriteFont BodyFace => WidgetPaint.PartFont(_bodyFont, _themeBatch, BodyStyle)!;

    private TooltipMetrics ThemedMetrics(out Vector2 minimum)
    {
        var metrics = Metrics;
        if (!WidgetMetrics.TryGet(_bodyFont, _themeBatch, BodyStyle, out var theme))
        {
            minimum = default;
            return metrics;
        }
        minimum = theme.Minimum;
        if (metrics.PadX == 10 && theme.HasPad) metrics.PadX = theme.PadX;
        if (metrics.PadY == 8 && theme.HasPad) metrics.PadY = theme.PadY;
        if (metrics.TitleGap == 5 && theme.Gap > 0) metrics.TitleGap = theme.Gap;
        if (metrics.LineSpacing == 3 && theme.Gap > 0) metrics.LineSpacing = theme.Gap;
        return metrics;
    }

    private Rect ThemedLayout(SpriteFont title, SpriteFont font, out TooltipMetrics metrics, out TooltipBodyLayout body)
    {
        metrics = ThemedMetrics(out Vector2 minimum);
        float width = ResolveMaxWidth();
        var key = new LayoutKey(title, font, WidgetPaint.FontRevision(title), WidgetPaint.FontRevision(font),
            _title, _titleRight, _linesRevision, width, TitleScale, minimum,
            new(metrics.PadX, metrics.PadY, metrics.TitleGap, metrics.TitleRightGap), new(metrics.LineSpacing, metrics.IconGap));
        if (_themeBody is null || _layoutKey != key)
        {
            _themeSize = MeasureLayout(title, _title, _titleRight, font, font, _lines, metrics, width, TitleScale, out _themeBody, minimum);
            _layoutKey = key;
        }
        body = _themeBody;
        return PlaceLayout(_themeSize, _anchor, Viewport, metrics, AnchorMode);
    }

    private void DrawThemed(WidgetPaint paint)
    {
        SpriteFont title = TitleFace, font = BodyFace;
        Rect bounds = ThemedLayout(title, font, out TooltipMetrics metrics, out TooltipBodyLayout body);
        paint.BeginWindow(bounds);
        var box = paint.Begin(bounds, BodyStyle, StyleState.Rest, ref _themeBox, window: true, opacity: Opacity);
        var sink = new ThemeTooltipSink(paint, title, font, DividerStyleName ?? "tooltip.divider", _themeDivider, Opacity);
        if (Backdrop is TooltipBackdrop backdrop)
            TooltipBackdropPainter.Draw(ref sink, new(bounds.X + 1, bounds.Y + 1, bounds.Width - 2, bounds.Height - 2), backdrop, Opacity);
        paint.BeginClip(bounds);
        DrawContents(ref sink, title, font, bounds, body, metrics);
        paint.EndClip();
        _themeDivider = sink.Divider;
        paint.End(box);
        paint.EndWindow();
    }

    private struct ThemeTooltipSink(WidgetPaint paint, SpriteFont title, SpriteFont body, string divider,
        WidgetPart part, float opacity) : ITooltipSink
    {
        internal WidgetPart Divider = part;

        public void Fill(in Rect bounds, Vector4 color) =>
            paint.Box(bounds, divider, StyleState.Rest, ref Divider, opacity: opacity);

        public void Border(in Rect bounds, float thickness, Vector4 color) { }

        public void Sprite(Texture2D texture, in Rect destination, Vector4 sourceUV, Vector4 tint) =>
            paint.Image(destination, texture, sourceUV, tint);

        public void Text(bool titleFont, string text, Vector2 position, Vector4 color, float scale) =>
            paint.Line(titleFont ? title : body, text, position, color, scale);

        public void TextRuns(bool titleFont, string text, ReadOnlySpan<ColoredTextRun> runs, Vector2 position, float scale, float fade) =>
            paint.Lines(titleFont ? title : body, text, runs, position, scale, fade);
    }
}
