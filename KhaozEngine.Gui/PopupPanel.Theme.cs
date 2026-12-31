using System;
using System.Numerics;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;
using KhaozEngine.Windowing;

namespace KhaozEngine.Gui;

public sealed partial class PopupPanel
{
    /// <summary>The modal panel style name in the canvas theme, defaulting to dialog.</summary>
    public string? StyleName { get; set; }

    /// <summary>The heading band style name in the canvas theme, defaulting to window.title.</summary>
    public string? TitleStyleName { get; set; }

    /// <summary>The footer band style name in the canvas theme, defaulting to window.footer.</summary>
    public string? FooterStyleName { get; set; }

    private SpriteBatch? _themeBatch;
    private WidgetPart _dialog, _titleBand, _footer, _scrim;
    private WidgetPart[] _actions = [];

    private string DialogStyle => StyleName ?? "dialog";
    private string TitleStyle => TitleStyleName ?? "window.title";
    private SpriteFont? LayoutBodyFont => WidgetPaint.TextFont(BodyFont, _themeBatch, "text");
    private float LayoutPadding => ContentPadding == 12 &&
        WidgetMetrics.TryGet(BodyFont, _themeBatch, DialogStyle, out var metrics) && metrics.PadX > 0 ? metrics.PadX : ContentPadding;
    private float LayoutTitleHeight => TitleBarHeight == 36 &&
        WidgetMetrics.TryGet(TitleFont, _themeBatch, TitleStyle, out var metrics)
        ? MathF.Max(metrics.Minimum.Y, WidgetPaint.TextFont(TitleFont, _themeBatch, "text.title")!.LineHeight + metrics.PadY * 2)
        : TitleBarHeight;

    private float LayoutRowHeight(bool header)
    {
        float height = header ? HeaderRowHeight : RowHeight;
        if (height != (header ? 28 : 24) || !WidgetMetrics.TryGet(BodyFont, _themeBatch,
                header ? "list.group" : "list.row", out var metrics)) return height;
        return MathF.Max(metrics.Minimum.Y, LayoutBodyFont!.LineHeight + metrics.PadY * 2);
    }

    private void DrawThemed(SpriteBatch batch, Texture2D white, Pointer pointer, WidgetPaint paint)
    {
        Rect panel = PanelRect();
        paint.Box(ScrimRect(), "scrim", StyleState.Rest, ref _scrim, opacity: ScrimOpacity * Opacity);
        paint.BeginWindow(panel);
        var body = paint.Begin(panel, DialogStyle, StyleState.Rest, ref _dialog, opacity: Opacity, window: true);
        var title = paint.Begin(new(panel.X, panel.Y, panel.Width, LayoutTitleHeight), TitleStyle,
            StyleState.Rest, ref _titleBand, opacity: Opacity);
        paint.Text(title.Content, "text.title", TitleContent.Resolve(), ThemeTextAnchor.Centre,
            (Color)GuiDraw.WithOpacity(TitleColor, Opacity));
        paint.End(title);
        Rect content = ContentRect();
        paint.BeginRegion(content);
        try { DrawRows(batch, white, content, cull: true); }
        finally { paint.EndRegion(); }
        var footer = paint.Begin(new(panel.X, panel.Bottom - FooterHeight, panel.Width, FooterHeight),
            FooterStyleName ?? "window.footer", StyleState.Rest, ref _footer, opacity: Opacity);
        DrawThemedActions(paint, pointer, panel);
        paint.End(footer);
        paint.End(body);
        paint.EndWindow();
    }

    private void DrawThemedActions(WidgetPaint paint, Pointer pointer, Rect panel)
    {
        int count = _footerButtons.Count;
        if (_actions.Length < Math.Max(2, count)) Array.Resize(ref _actions, Math.Max(2, count));
        if (count == 0)
        {
            DrawThemedAction(paint, pointer, DismissBounds(), DismissContent.Resolve(), true, false, 0);
            if (ShowPrimaryAction)
                DrawThemedAction(paint, pointer, PrimaryBounds(), PrimaryActionContent.Resolve(), PrimaryActionEnabled, true, 1);
            return;
        }

        float width = FooterButtonWidth(panel, count);
        float left = panel.X + (panel.Width - width * count - BtnGap * (count - 1)) / 2;
        float y = panel.Bottom - FooterHeight + (FooterHeight - BtnH) / 2;
        for (int i = 0; i < count; i++)
        {
            var action = _footerButtons[i];
            var bounds = new Rect(left + (count - 1 - i) * (width + BtnGap), y, width, BtnH);
            DrawThemedAction(paint, pointer, bounds, action.Label.Resolve(), action.Enabled, i == 0, i);
        }
    }

    private void DrawThemedAction(WidgetPaint paint, Pointer pointer, Rect bounds, string text, bool enabled, bool primary, int index) =>
        paint.Button(bounds, primary ? "button.primary" : "button.quiet", text,
            WidgetPaint.State(enabled, pointer.IsPressingIn(bounds), hovered: pointer.IsHoveringIn(bounds)),
            Opacity, 1, ref _actions[index], endsWithDots: true);
}
