using System;
using System.Numerics;
using KhaozEngine.App;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;
using KhaozEngine.Windowing;

namespace KhaozEngine.Gui;

public sealed partial class ScrollablePanel
{
    /// <summary>The panel style name in the canvas theme, defaulting to list.</summary>
    public string? StyleName { get; set; }

    /// <summary>The header style name in the canvas theme, defaulting to list.group.</summary>
    public string? HeaderStyleName { get; set; }

    private string? _scrollbarStyleName;
    private string _thumbStyle = "scrollbar.knob";

    /// <summary>The scrollbar style name in the canvas theme, defaulting to scrollbar.</summary>
    public string? ScrollbarStyleName
    {
        get => _scrollbarStyleName;
        set
        {
            _scrollbarStyleName = value;
            _thumbStyle = value is null ? "scrollbar.knob" : value + ".knob";
        }
    }

    /// <summary>The window theme to use for layout before the first draw.</summary>
    public WindowTheme? Theme { get; set; }

    private SpriteBatch? _themeBatch;
    private WindowTheme? LayoutTheme => _themeBatch is null ? Theme : WidgetPaint.FindTheme(null, _themeBatch);
    private WidgetPart _themePanel, _themeHeader, _themeScrim, _themeScroll, _themeThumb;
    private WidgetPointerState _scrollHover;
    private float? _scrollbarGrab;
    private Pointer? _scrollPointer;
    private ulong _scrollFrame;
    private int _pressedItem = -1;

    internal bool ScrollbarDragging => _scrollbarGrab.HasValue && _scrollPointer?.FrameNumber == _scrollFrame;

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

    private (Rect Track, Rect Inner, Rect Thumb) ScrollbarGeometry()
    {
        Rect body = ContentBounds;
        float width = ScrollbarWidth(body);
        if (width <= 0 || body.Height <= 0) return default;
        var track = new Rect(body.Right - width, body.Y, width, body.Height);
        WidgetMetrics.TryGet(LayoutTheme, ScrollbarStyleName ?? "scrollbar", out var bar);
        WidgetMetrics.TryGet(LayoutTheme, _thumbStyle, out var thumb);
        Rect inner = bar.Content(track);
        var theme = LayoutTheme!;
        float minimum = thumb.Minimum.Y > 0 ? thumb.Minimum.Y : 12 * theme.Factor / theme.PassScales.PixelsPerUnit(ThemePass.Default);
        float height = Math.Min(inner.Height, Math.Max(minimum, inner.Height * body.Height / ContentHeight));
        Rect knob = new(inner.X, inner.Y + (inner.Height - height) * ScrollOffset / MaxScroll, inner.Width, height);
        return (track, inner, knob);
    }

    private void ReadScrollGesture(Pointer pointer)
    {
        bool continuous = ReferenceEquals(_scrollPointer, pointer) && pointer.FrameNumber - _scrollFrame <= 1;
        _scrollPointer = pointer;
        _scrollFrame = pointer.FrameNumber;
        if (!continuous || pointer.IsPressOriginFresh || !OwnsScrollGesture(pointer))
        {
            _scrollbarGrab = null;
            _pressedItem = -1;
        }
        if (pointer.IsPressOriginFresh && OwnsScrollGesture(pointer) && !pointer.IsConsumed)
            _pressedItem = ItemAt(pointer);
    }

    private bool OwnsScrollGesture(Pointer pointer) => LayoutTheme is not null && TransitionAlpha > 0 &&
        pointer.WindowFocused && !pointer.IsOccluded(pointer.PressOrigin) && !pointer.IsOccluded(pointer.Position);

    private bool UpdateScrollbar(Pointer pointer)
    {
        var (track, inner, thumb) = ScrollbarGeometry();
        if (_resizing || track.Width <= 0 || !OwnsScrollGesture(pointer))
        {
            _scrollbarGrab = null;
            return false;
        }
        if (pointer.IsPressOriginFresh && !pointer.IsConsumed &&
            (pointer.IsTapIn(track) || pointer.IsPressingIn(track)))
        {
            if (!thumb.Contains(pointer.Position))
                ScrollTo(ScrollOffset + (pointer.Position.Y < thumb.Y ? -ContentBounds.Height : ContentBounds.Height));
            else if (pointer.IsDown)
                _scrollbarGrab = pointer.Position.Y - thumb.Y;
            pointer.ConsumeGesture();
            return true;
        }
        if (!pointer.IsDown) _scrollbarGrab = null;
        if (_scrollbarGrab is not { } grab) return false;
        float travel = inner.Height - thumb.Height;
        if (travel > 0) ScrollTo((pointer.Position.Y - inner.Y - grab) * MaxScroll / travel);
        return true;
    }

    private void DrawThemedScrollbar(WidgetPaint paint)
    {
        var (track, _, thumb) = ScrollbarGeometry();
        if (track.Width <= 0) return;
        bool hover = paint.Hovered(_scrollHover);
        var bar = paint.Begin(track, ScrollbarStyleName ?? "scrollbar", WidgetPaint.State(hovered: hover),
            ref _themeScroll, opacity: TransitionAlpha);
        paint.Box(thumb, _thumbStyle, WidgetPaint.State(pressed: ScrollbarDragging, hovered: hover),
            ref _themeThumb, opacity: TransitionAlpha);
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
