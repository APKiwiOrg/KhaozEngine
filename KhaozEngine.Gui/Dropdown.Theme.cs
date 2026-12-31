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
    private Pointer? _themePointer;

    private void DrawThemed(WidgetPaint paint)
    {
        if (Opacity <= 0) return;
        var trigger = paint.Begin(TriggerBounds, StyleName ?? "dropdown",
            WidgetPaint.State(pressed: _themePointer?.IsPressingIn(TriggerBounds) == true, selected: IsOpen, hovered: _themePointer?.IsHoveringIn(TriggerBounds) == true), ref _themeTrigger,
            focus: _themeFocus, opacity: Opacity, padX: 6);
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

    private void DrawThemedOverlay(WidgetPaint paint, Pointer pointer, Rect list)
    {
        if (Opacity <= 0) return;
        _themeOptions ??= new WidgetPart[_options.Count];
        if (PopupViewport is Rect viewport) paint.BeginClip(viewport);
        var menu = paint.Begin(list, MenuStyleName ?? "menu", StyleState.Rest, ref _themeMenu, opacity: Opacity);
        paint.BeginClip(list);
        int first = FirstVisibleIndex, end = first + VisibleOptionCount;
        for (int i = first; i < end; i++)
        {
            Rect row = PopupViewport.HasValue ? _popup.RowBounds(i) : OptionBounds(i);
            Rect hit = OptionBounds(i);
            bool selected = i == SelectedIndex;
            var entry = paint.Begin(row, RowStyleName ?? "menu.row",
                WidgetPaint.State(pressed: pointer.IsPressingIn(hit), selected: selected, hovered: pointer.IsPointerIn(hit)),
                ref _themeOptions[i], focus: i == HighlightedIndex, opacity: Opacity, padX: 6);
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
        if (PopupViewport.HasValue) paint.EndClip();
    }
}
