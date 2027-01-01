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

    /// <summary>The window theme to use for layout before the first draw.</summary>
    public WindowTheme? Theme { get; set; }

    private SpriteBatch? _themeBatch;
    private WindowTheme? LayoutTheme => _themeBatch is null ? Theme : WidgetPaint.FindTheme(null, _themeBatch);
    private WidgetPart _themePanel, _themeHeader, _themeScrim, _themeScroll, _themeThumb;
    private WidgetPointerState _scrollHover;

    private string PanelStyle => StyleName ?? "list";

    private (float Height, float Spacing) RowMetrics()
    {
        var theme = LayoutTheme;
        if (!WidgetMetrics.TryGet(theme, "list.row", out var row)) return (ItemHeight, ItemSpacing);
        WidgetMetrics.TryGet(theme, PanelStyle, out var panel);
        return (_setItemHeight ?? MathF.Max(row.Minimum.Y,
            theme!.PartFont("list.row", ThemePass.Default).LineHeight + row.Vertical), _setItemSpacing ?? panel.Gap);
    }

    private Rect RowsBounds
    {
        get
        {
            Rect body = ContentBounds;
            return body with { Width = body.Width - ScrollbarWidth(body) };
        }
    }

    private float ScrollbarWidth(Rect body) =>
        MaxScroll > 0 && body.Width > 0 && WidgetMetrics.TryGet(LayoutTheme, ScrollbarStyleName ?? "scrollbar", out var metrics)
            ? MathF.Min(body.Width, MathF.Max(8, metrics.Minimum.X)) : 0;

    private void DrawThemed(WidgetPaint paint)
    {
        paint.Box(CurrentBounds, PanelStyle, StyleState.Rest, ref _themePanel, opacity: TransitionAlpha);
    }

    private void DrawThemedScrollbar(WidgetPaint paint)
    {
        Rect body = ContentBounds;
        if (MaxScroll <= 0 || body.Height <= 0 || body.Width <= 0) return;
        string style = ScrollbarStyleName ?? "scrollbar";
        float width = ScrollbarWidth(body);
        Rect track = new(body.Right - width, body.Y, width, body.Height);
        StyleState state = WidgetPaint.State(hovered: paint.Hovered(_scrollHover));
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
