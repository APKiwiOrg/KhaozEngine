using System;
using System.Numerics;
using KhaozEngine.App;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;

namespace KhaozEngine.Gui;

public sealed partial class ScrollablePanel
{
    /// <summary>The panel style name in the canvas theme, defaulting to list.</summary>
    public string? StyleName { get; set; }

    /// <summary>The header style name in the canvas theme, defaulting to list.group.</summary>
    public string? HeaderStyleName { get; set; }

    /// <summary>The scrollbar style name in the canvas theme, defaulting to scrollbar.</summary>
    public string? ScrollbarStyleName { get; set; }

    private SpriteBatch? _themeBatch;
    private WidgetPart _themePanel, _themeHeader, _themeScrim, _themeScroll, _themeThumb;
    private bool _scrollHover;

    private string PanelStyle => StyleName ?? "list";

    private (float Height, float Spacing) RowMetrics()
    {
        if (!WidgetMetrics.TryGet(null, _themeBatch, "list.row", out var metrics)) return (ItemHeight, ItemSpacing);
        float height = ItemHeight;
        if (height == 40)
            height = MathF.Max(metrics.Minimum.Y, WidgetPaint.PartFont(null, _themeBatch, "list.row")!.LineHeight + 2 * metrics.PadY);
        return (height, ItemSpacing == 4 ? metrics.Gap : ItemSpacing);
    }

    private void DrawThemed(WidgetPaint paint)
    {
        paint.Box(CurrentBounds, PanelStyle, StyleState.Rest, ref _themePanel, opacity: TransitionAlpha);
    }

    private void DrawThemedScrollbar(WidgetPaint paint)
    {
        Rect body = ContentBounds;
        if (MaxScroll <= 0 || body.Height <= 0 || body.Width <= 0) return;
        string style = ScrollbarStyleName ?? "scrollbar";
        float width = MathF.Min(body.Width, MathF.Max(8, paint.Minimum(style).X));
        Rect track = new(body.Right - width, body.Y, width, body.Height);
        StyleState state = WidgetPaint.State(hovered: _scrollHover);
        var bar = paint.Begin(track, style, state, ref _themeScroll, opacity: TransitionAlpha);
        Rect inside = bar.Content;
        string thumbStyle = ScrollbarStyleName is null ? "scrollbar.knob" : style + ".knob";
        float minimum = paint.Minimum(thumbStyle).Y;
        if (minimum <= 0) minimum = paint.Height(12);
        float height = MathF.Min(inside.Height, MathF.Max(minimum, inside.Height * body.Height / ContentHeight));
        var knob = new Rect(inside.X, inside.Y + (inside.Height - height) * Math.Clamp(ScrollOffset / MaxScroll, 0, 1),
            inside.Width, height);
        paint.Box(knob, thumbStyle, state, ref _themeThumb, opacity: TransitionAlpha);
        paint.End(bar);
    }

    private void DrawThemedHeader(WidgetPaint paint, LocalizedText title)
    {
        var header = paint.Begin(HeaderBounds, HeaderStyleName ?? "list.group",
            WidgetPaint.State(pressed: _resizing), ref _themeHeader, opacity: TransitionAlpha, padX: 8);
        Vector4? ink = WidgetPaint.CallerColor(HeaderTextColor, new(0.90f, 0.92f, 0.96f, 1));
        paint.Label(header, title.Resolve(), ref _themeHeader, ThemeTextAnchor.Left, ink: ink is { } color ? (Color)color : null, endsWithDots: true);
        paint.End(header);
    }
}
