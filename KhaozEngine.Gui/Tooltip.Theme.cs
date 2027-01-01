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
        string TitleText, string RightText, int LinesRevision, float Width, float Scale, Vector2 Minimum, Vector4 Pads, Vector4 Gaps);

    private SpriteBatch? _themeBatch;
    private int _linesRevision;
    private LayoutKey _layoutKey;
    private TooltipBodyLayout? _themeBody;
    private Vector2 _themeSize;
    private ThemeMotion _motion;
    private ulong _lastFrame;
    private Rect _lastBounds;
    private LayoutKey _lastContent;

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
        if (metrics.PadX == 10 && theme.HasPad) { metrics.PadX = theme.Pad.X; metrics.RightPad = theme.Pad.Z; }
        if (metrics.PadY == 8 && theme.HasPad) { metrics.PadY = theme.Pad.Y; metrics.BottomPad = theme.Pad.W; }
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
            new(metrics.PadX, metrics.PadY, metrics.Right, metrics.BottomPad ?? metrics.PadY),
            new(metrics.TitleGap, metrics.TitleRightGap, metrics.LineSpacing, metrics.IconGap));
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
        var theme = paint.HostTheme;
        if (_lastFrame == 0 || theme.FrameNumber - _lastFrame > 1)
            _motion.Snap(false, theme.Clock);
        else if (bounds != _lastBounds || _lastContent != _layoutKey)
            _motion.Snap(true, theme.Clock);
        (_lastFrame, _lastBounds, _lastContent) = (theme.FrameNumber, bounds, _layoutKey);
        _motion.Advance(true, theme.Clock, theme.Steps(BodyStyle));
        bool moving = paint.BeginMotion(bounds, _motion);
        try { DrawThemedBody(paint, title, font, bounds, metrics, body); }
        catch { paint.CancelMotion(moving); throw; }
        paint.EndMotion(moving);
    }

    private void DrawThemedBody(WidgetPaint paint, SpriteFont title, SpriteFont font, Rect bounds,
        TooltipMetrics metrics, TooltipBodyLayout body)
    {
        paint.BeginWindow(bounds);
        var box = paint.Begin(bounds, BodyStyle, StyleState.Rest, ref _themeBox, window: true, opacity: Opacity);
        Vector4 bodyInk = paint.Ink(box);
        Vector4 titleInk = paint.TextInk(TitleStyleName ?? "tooltip.title", Opacity);
        var sink = new ThemeTooltipSink(paint, title, font, DividerStyleName ?? "tooltip.divider", _themeDivider, Opacity,
            bodyInk, titleInk);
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
        WidgetPart part, float opacity, Vector4 bodyInk, Vector4 titleInk) : ITooltipSink
    {
        internal WidgetPart Divider = part;

        public void Fill(in Rect bounds, Vector4 color) =>
            paint.Box(bounds, divider, StyleState.Rest, ref Divider, opacity: opacity);

        public void Border(in Rect bounds, float thickness, Vector4 color) { }

        public void Sprite(Texture2D texture, in Rect destination, Vector4 sourceUV, Vector4 tint) =>
            paint.Image(destination, texture, sourceUV, tint);

        public void Text(bool titleFont, string text, Vector2 position, Vector4 color, float scale)
        {
            Vector4 defaultTitle = GuiDraw.WithOpacity(new(0.86f, 0.88f, 0.94f, 1), opacity);
            Vector4 defaultRight = GuiDraw.WithOpacity(new(0.71f, 0.71f, 0.75f, 1), opacity);
            Vector4 ink = color == defaultTitle ? titleInk :
                color == defaultRight || color == GuiDraw.WithOpacity(Vector4.One, opacity) ? bodyInk : color;
            paint.Line(titleFont ? title : body, text, position, ink, scale);
        }

        public void TextRuns(bool titleFont, string text, ReadOnlySpan<ColoredTextRun> runs, Vector2 position, float scale, float fade) =>
            paint.Lines(titleFont ? title : body, text, runs, position, scale, fade, defaultInk: Vector4.One,
                replacement: WithUnscaledAlpha(titleFont ? titleInk : bodyInk, fade));

        private static Vector4 WithUnscaledAlpha(Vector4 color, float fade) =>
            fade > 0 ? color with { W = color.W / fade } : color;
    }
}
