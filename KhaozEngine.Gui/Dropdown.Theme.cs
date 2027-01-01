using System;
using System.Numerics;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;
using KhaozEngine.Windowing;

namespace KhaozEngine.Gui;

public sealed partial class Dropdown
{
    /// <summary>The trigger style name in the canvas theme, defaulting to dropdown.</summary>
    public string? StyleName { get; set; }

    /// <summary>The popup style name in the canvas theme, defaulting to menu.</summary>
    public string? MenuStyleName { get; set; }

    /// <summary>The option style name in the canvas theme, defaulting to menu.row.</summary>
    public string? RowStyleName { get; set; }

    private readonly Vector4 _defaultInk = GuiTheme.Default.TextMuted, _defaultSelectedInk = GuiTheme.Default.AccentBright;
    private WidgetPart _themeTrigger, _themeMenu, _themeScrollbar;
    private WidgetPart[]? _themeOptions;
    private bool _themeFocus;
    private WidgetPointerState _themePointer;
    private SpriteBatch? _themeBatch;
    private int _themeHoverRow = -1, _themePressRow = -1;

    private void DrawThemed(WidgetPaint paint)
    {
        if (Opacity <= 0) return;
        var trigger = paint.Begin(TriggerBounds, StyleName ?? "dropdown",
            WidgetPaint.State(pressed: paint.Pressed(_themePointer), selected: IsOpen, hovered: paint.Hovered(_themePointer)), ref _themeTrigger,
            focus: _themeFocus && paint.Current(_themePointer.Frame), opacity: Opacity, padX: 6);
        Vector4? ink = WidgetPaint.CallerColor(TextColor, _defaultInk);
        Rect content = trigger.Content;
        if (ShowChevron)
        {
            float side = MathF.Min(content.Height, paint.Height(18));
            Rect icon = new(content.Right - side, content.Y + (content.Height - side) / 2, side, side);
            Vector4? iconInk = WidgetPaint.CallerColor(ChevronColor, _defaultInk);
            if (!paint.Icon(trigger, IsOpen ? "up" : "open", icon, ink: iconInk))
                paint.Arrow(icon, IsOpen, paint.Ink(trigger, iconInk));
            content = content with { Width = MathF.Max(0, content.Width - side) };
        }
        paint.Label(trigger with { Content = content }, SelectedLabel, ref _themeTrigger, ThemeTextAnchor.Left,
            TextScale, ink is { } overrideInk ? (Color)overrideInk : null);
        paint.End(trigger);
    }

    private void CaptureOptionStates(Pointer pointer)
    {
        int first = FirstVisibleIndex, end = first + VisibleOptionCount;
        for (int i = first; i < end; i++)
        {
            Rect bounds = OptionBounds(i);
            if (!pointer.IsPointerIn(bounds)) continue;
            _themeHoverRow = i;
            if (pointer.IsPressingIn(bounds)) _themePressRow = i;
            return;
        }
    }

    private void DrawThemedOverlay(WidgetPaint paint, Rect list)
    {
        if (Opacity <= 0) return;
        _themeOptions ??= new WidgetPart[_options.Count];
        if (PopupViewport is Rect viewport) paint.BeginClip(viewport);
        var menu = paint.Begin(list, MenuStyleName ?? "menu", StyleState.Rest, ref _themeMenu, opacity: Opacity);
        paint.BeginClip(list);
        WidgetBox? focus = null;
        int first = FirstVisibleIndex, end = first + VisibleOptionCount;
        bool current = paint.Current(_themePointer.Frame);
        for (int i = first; i < end; i++)
        {
            Rect row = PopupViewport.HasValue ? _popup.RowBounds(i) : OptionBounds(i);
            bool selected = i == SelectedIndex;
            bool highlighted = i == HighlightedIndex;
            bool whole = row.Y >= list.Y && row.Bottom <= list.Bottom;
            var entry = paint.Begin(row, RowStyleName ?? "menu.row",
                WidgetPaint.State(pressed: current && i == _themePressRow, selected: selected, hovered: current && i == _themeHoverRow),
                ref _themeOptions[i], focus: highlighted && !whole, opacity: Opacity, padX: 6);
            if (highlighted && whole) focus = entry;
            Vector4? ink = selected ? WidgetPaint.CallerColor(SelectedTextColor, _defaultSelectedInk) :
                WidgetPaint.CallerColor(TextColor, _defaultInk);
            paint.Label(entry, _options[i].Content.Resolve(), ref _themeOptions[i], ThemeTextAnchor.Left,
                TextScale, ink is { } supplied ? (Color)supplied : null);
            paint.End(entry);
        }
        Rect indicator = _popup.ScrollIndicatorBounds();
        if (PopupViewport.HasValue && indicator.Width > 0)
            paint.Box(indicator, "scrollbar.knob", StyleState.Rest, ref _themeScrollbar, opacity: Opacity);
        paint.EndClip();
        paint.End(menu);
        if (focus is { } entryFocus) paint.FocusOverlay(entryFocus);
        if (PopupViewport.HasValue) paint.EndClip();
    }
}
