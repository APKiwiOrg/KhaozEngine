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

    /// <summary>The title's horizontal alignment in the canvas theme.</summary>
    public GuiAlign TitleAlignment { get; set; } = GuiAlign.Left;

    private SpriteBatch? _themeBatch;
    private WidgetPart _dialog, _titleBand, _footer, _scrim;
    private WidgetPart[] _actions = [];
    private WidgetPointerState[] _actionStates = [];
    private ThemedRow[] _themeRows = [];
    private RowLayout _rowLayout;
    private bool _themeRowsValid;
    private float _themeContentHeight;
    private readonly Vector4 _initialTitle = Vector4.One, _initialHeader = new(0.71f, 0.75f, 0.82f, 1),
        _initialLabel = new(0.67f, 0.69f, 0.73f, 1);

    private struct ThemedRow
    {
        internal float Height;
        internal WidgetPart Label, Value;
    }

    private readonly record struct RowLayout(SpriteFont Font, int Revision, float Width, float Regular, float Heading,
        float Spacer, float Icon, bool Wrap, float Gap);

    private string DialogStyle => StyleName ?? "dialog";
    private string TitleStyle => TitleStyleName ?? "window.title";
    private WindowTheme? LayoutTheme => WidgetPaint.FindTheme(BodyFont ?? TitleFont, _themeBatch);
    private SpriteFont? LayoutBodyFont => WidgetPaint.TextFont(BodyFont, _themeBatch, "text");
    private Vector4 LayoutInsets => ContentPadding == 12 &&
        WidgetMetrics.TryGet(LayoutTheme, DialogStyle, out var metrics) && metrics.HasPad ? metrics.Pad : new(ContentPadding);
    private float LayoutHorizontal => LayoutInsets.X + LayoutInsets.Z;
    private float LayoutVertical => LayoutInsets.Y + LayoutInsets.W;
    private float LayoutInsetShift => (LayoutInsets.X - LayoutInsets.Z) / 2;
    private float LayoutTitleHeight => TitleBarHeight == 36 &&
        WidgetMetrics.TryGet(LayoutTheme, TitleStyle, out var metrics)
        ? MathF.Max(metrics.Minimum.Y, LayoutTheme!.Font("text.title").LineHeight + metrics.Vertical)
        : TitleBarHeight;

    private float LayoutButtonHeight
    {
        get
        {
            float height = BtnH;
            var theme = LayoutTheme;
            if (WidgetMetrics.TryGet(theme, "button.quiet", out var quiet)) height = Math.Max(height, quiet.Minimum.Y);
            if ((_footerButtons.Count > 0 || ShowPrimaryAction) && WidgetMetrics.TryGet(theme, "button.primary", out var primary))
                height = Math.Max(height, primary.Minimum.Y);
            return height;
        }
    }

    private float LayoutFooterHeight => FooterHeight + (LayoutButtonHeight - BtnH);

    private Rect LayoutFooter(Rect panel)
    {
        Vector4 pad = LayoutInsets;
        float bottom = LayoutTheme is null ? panel.Bottom : panel.Bottom - pad.W;
        return new(panel.X + pad.X, bottom - LayoutFooterHeight, panel.Width - pad.X - pad.Z, LayoutFooterHeight);
    }

    private float LayoutRowHeight(bool header)
    {
        float height = header ? HeaderRowHeight : RowHeight;
        if (height != (header ? 28 : 24) || !WidgetMetrics.TryGet(LayoutTheme,
                header ? "list.group" : "list.row", out var metrics)) return height;
        float lineHeight = LayoutTheme!.Font(header ? "text.heading" : "text").LineHeight;
        return MathF.Max(metrics.Minimum.Y, lineHeight + metrics.Vertical);
    }

    private float ThemedContentHeight(float width)
    {
        var theme = LayoutTheme!;
        SpriteFont font = theme.Font("text");
        WidgetMetrics.TryGet(theme, "list", out var list);
        var layout = new RowLayout(font, WidgetPaint.FontRevision(font), width, LayoutRowHeight(false),
            LayoutRowHeight(true), SpacerHeight, IconSize, WrapLongLabels, list.Gap);
        if (_themeRowsValid && _rowLayout == layout) return _themeContentHeight;
        if (_themeRows.Length != _rows.Count) Array.Resize(ref _themeRows, _rows.Count);
        _rowLayout = layout;
        _themeRowsValid = true;
        _themeContentHeight = 0;
        for (int i = 0; i < _rows.Count; i++)
        {
            var row = _rows[i];
            float height = row.Type switch
            {
                PopupRowType.Header => layout.Heading,
                PopupRowType.Spacer => layout.Spacer,
                _ => layout.Regular,
            };
            if (row.Type == PopupRowType.Stat && layout.Wrap && string.IsNullOrEmpty(row.Value))
                height = Math.Max(height, TextLayout.MeasureWrappedHeight(font, row.Label, Math.Max(1, width - LabelIndent(row))));
            _themeRows[i].Height = height;
            _themeContentHeight += height + (i < _rows.Count - 1 ? layout.Gap : 0);
        }
        return _themeContentHeight;
    }

    private void CaptureActionStates(Pointer pointer)
    {
        var theme = LayoutTheme;
        if (theme is null) return;
        int count = _footerButtons.Count;
        if (_actionStates.Length < Math.Max(2, count)) Array.Resize(ref _actionStates, Math.Max(2, count));
        if (count == 0)
        {
            _actionStates[0] = WidgetPointerState.Read(theme, pointer, DismissBounds());
            _actionStates[1] = ShowPrimaryAction ? WidgetPointerState.Read(theme, pointer, PrimaryBounds()) : default;
            return;
        }

        Rect panel = PanelRect();
        for (int i = 0; i < count; i++)
            _actionStates[i] = WidgetPointerState.Read(theme, pointer, ActionBounds(panel, count, i));
    }

    private void DrawThemed(WidgetPaint paint)
    {
        Rect panel = PanelRect();
        paint.Box(ScrimRect(), "scrim", StyleState.Rest, ref _scrim, opacity: ScrimOpacity * Opacity);
        paint.BeginWindow(panel);
        try
        {
            var body = paint.Begin(panel, DialogStyle, StyleState.Rest, ref _dialog, opacity: Opacity, window: true);
            Vector4 pad = LayoutInsets;
            var title = paint.Begin(new(panel.X + pad.X, panel.Y + pad.Y, panel.Width - LayoutHorizontal, LayoutTitleHeight),
                TitleStyle, StyleState.Rest, ref _titleBand, opacity: Opacity);
            paint.Label(title, title.Content, "text.title", TitleContent.Resolve(), ref _titleBand, WidgetPaint.Anchor(TitleAlignment),
                TitleColor == _initialTitle ? null : (Color)TitleColor);
            paint.End(title);
            Rect content = ContentRect();
            paint.BeginRegion(content);
            DrawThemedRows(paint, body, content);
            paint.EndRegion();
            var footer = paint.Begin(LayoutFooter(panel), FooterStyleName ?? "window.footer", StyleState.Rest, ref _footer,
                opacity: Opacity);
            DrawThemedActions(paint, panel);
            paint.End(footer);
            paint.End(body);
        }
        catch { paint.AbandonWindow(); throw; }
        paint.EndWindow();
    }

    private void DrawThemedRows(WidgetPaint paint, WidgetBox body, Rect content)
    {
        ThemedContentHeight(content.Width);
        float y = content.Y - _scrollOffset;
        for (int i = 0; i < _rows.Count && y < content.Bottom; i++)
        {
            var row = _rows[i];
            ref ThemedRow layout = ref _themeRows[i];
            Rect bounds = new(content.X, y, content.Width, layout.Height);
            y += layout.Height + _rowLayout.Gap;
            if (bounds.Bottom <= content.Y || row.Type == PopupRowType.Spacer) continue;
            if (row.Type == PopupRowType.Header)
            {
                paint.Label(body, bounds, "text.heading", row.Label, ref layout.Label, ThemeTextAnchor.Left,
                    HeaderColor == _initialHeader ? null : (Color)HeaderColor);
                continue;
            }
            if (row.IconColor is { } color)
                paint.Solid(new(bounds.X, bounds.Y + (bounds.Height - IconSize) / 2, IconSize, IconSize), GuiDraw.WithOpacity(color, Opacity));
            float indent = LabelIndent(row);
            Rect label = bounds with { X = bounds.X + indent, Width = bounds.Width - indent };
            paint.Label(body, label, "text", row.Label, ref layout.Label, ThemeTextAnchor.Left,
                LabelColor == _initialLabel ? null : (Color)LabelColor, WrapLongLabels && string.IsNullOrEmpty(row.Value));
            paint.Label(body, bounds, "text.number", row.Value, ref layout.Value, ThemeTextAnchor.Right,
                row.ValueColor == Vector4.One ? null : (Color)row.ValueColor);
        }
    }

    private Rect ActionBounds(Rect panel, int count, int index)
    {
        Rect footer = LayoutFooter(panel);
        float width = FooterButtonWidth(panel, count);
        float left = footer.X + (footer.Width - width * count - BtnGap * (count - 1)) / 2;
        return new(left + (count - 1 - index) * (width + BtnGap),
            footer.Y + (footer.Height - LayoutButtonHeight) / 2, width, LayoutButtonHeight);
    }

    private void DrawThemedActions(WidgetPaint paint, Rect panel)
    {
        int count = _footerButtons.Count;
        if (_actions.Length < Math.Max(2, count)) Array.Resize(ref _actions, Math.Max(2, count));
        if (count == 0)
        {
            DrawThemedAction(paint, DismissBounds(), DismissContent.Resolve(), true, false, 0);
            if (ShowPrimaryAction)
                DrawThemedAction(paint, PrimaryBounds(), PrimaryActionContent.Resolve(), PrimaryActionEnabled, true, 1);
            return;
        }

        for (int i = 0; i < count; i++)
        {
            var action = _footerButtons[i];
            DrawThemedAction(paint, ActionBounds(panel, count, i), action.Label.Resolve(), action.Enabled, i == 0, i);
        }
    }

    private void DrawThemedAction(WidgetPaint paint, Rect bounds, string text, bool enabled, bool primary, int index)
    {
        var state = index < _actionStates.Length ? _actionStates[index] : default;
        paint.Button(bounds, primary ? "button.primary" : "button.quiet", text,
            WidgetPaint.State(enabled, paint.Pressed(state), hovered: paint.Hovered(state)),
            Opacity, 1, ref _actions[index], endsWithDots: true);
    }
}
