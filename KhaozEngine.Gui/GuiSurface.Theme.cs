using System;
using System.Numerics;
using KhaozEngine.App;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;

namespace KhaozEngine.Gui;

public sealed partial class GuiSurface
{
    /// <summary>The panel style name in the canvas theme, defaulting to box.</summary>
    public string? PanelStyleName { get; set; }

    /// <summary>The label style name in the canvas theme, defaulting to text.</summary>
    public string? LabelStyleName { get; set; }

    /// <summary>The button style name in the canvas theme, defaulting to button.</summary>
    public string? ButtonStyleName { get; set; }

    /// <summary>The icon button style name in the canvas theme, defaulting to button.icon.</summary>
    public string? IconButtonStyleName { get; set; }

    /// <summary>The stat chip style name in the canvas theme, defaulting to badge.</summary>
    public string? StatChipStyleName { get; set; }

    private readonly GuiStyle _constructionStyle = GuiStyle.Default;
    private WidgetPartStrip? _themeParts;

    private ref WidgetPart Part(Rect bounds, string style, int part = 0) =>
        ref (_themeParts ??= new()).Next(bounds, style, part);

    private bool DrawThemePanel(Rect bounds, Vector4 fill, Vector4? border = null, float width = 1)
    {
        if (!WidgetPaint.TryOpen(_batch!, out WidgetPaint paint)) return false;
        string style = PanelStyleName ?? "box";
        var box = paint.Begin(bounds, style, StyleState.Rest, ref Part(bounds, style), fill: fill);
        paint.End(paint.Border(box, border, width));
        return true;
    }

    private bool DrawThemeImage(Rect bounds, Texture2D texture, Vector4 uv, Vector4 tint)
    {
        if (!WidgetPaint.TryOpen(_batch!, out WidgetPaint paint)) return false;
        paint.Image(bounds, texture, uv, tint);
        return true;
    }

    private bool DrawThemeCooldown(Rect bounds, float fraction, Vector4? tint)
    {
        if (!WidgetPaint.TryOpen(_batch!, out WidgetPaint paint)) return false;
        paint.Cooldown(bounds, fraction, tint);
        return true;
    }

    private bool DrawThemeSwatch(Rect bounds, Vector4 color)
    {
        if (!WidgetPaint.TryOpen(_batch!, out WidgetPaint paint)) return false;
        paint.Solid(bounds, color);
        return true;
    }

    private bool DrawThemeIcon(Rect bounds, string id, Vector4 tint)
    {
        if (!WidgetPaint.TryOpen(_batch!, out WidgetPaint paint)) return false;
        var icon = paint.IconBox("text");
        return paint.Icon(icon, id, bounds, tint) || paint.AtlasIcon(IconAtlas, bounds, id, tint);
    }

    private bool DrawThemeLabel(SpriteFont font, string text, Vector2 origin, Vector4 ink, float scale)
    {
        if (!WidgetPaint.TryOpen(_batch!, out WidgetPaint paint)) return false;
        paint.Line(paint.Font(font, LabelStyleName ?? "text"), text, origin, ink, scale);
        return true;
    }

    private bool DrawThemeLabel(Rect bounds, string text, Vector4 ink, GuiAlign align, float scale)
    {
        if (!WidgetPaint.TryOpen(_batch!, out WidgetPaint paint)) return false;
        string style = LabelStyleName ?? "text";
        ref WidgetPart part = ref Part(bounds, style);
        var box = paint.Begin(bounds, style, StyleState.Rest, ref part, padX: 6);
        paint.Label(box, text, ref part, WidgetPaint.Anchor(align), scale, (Color)ink);
        paint.End(box);
        return true;
    }

    private bool DrawThemeButton(Rect bounds, LocalizedText text, GuiStyle colors, bool enabled, bool selected,
        bool hover, bool press, float scale)
    {
        if (!WidgetPaint.TryOpen(_batch!, out WidgetPaint paint)) return false;
        string style = ButtonStyleName ?? "button";
        ref WidgetPart part = ref Part(bounds, style);
        var box = paint.Begin(bounds, style, WidgetPaint.State(enabled, press, selected, hover), ref part);
        Vector4 ink = colors.ResolveText(enabled, hover, press);
        Vector4 ordinary = _constructionStyle.ResolveText(enabled, hover, press);
        box = paint.Border(box, WidgetPaint.CallerColor(colors.ResolveBorder(enabled, selected, hover, press),
            _constructionStyle.ResolveBorder(enabled, selected, hover, press)), colors.BorderThickness);
        paint.Label(box, text.Resolve(), ref part, scale: scale, ink: ink == ordinary ? null : (Color)ink);
        paint.End(box);
        return true;
    }

    private bool DrawThemeIconButton(Rect bounds, string id, GuiStyle colors, bool enabled, bool selected, bool hover, bool press)
    {
        if (!WidgetPaint.TryOpen(_batch!, out WidgetPaint paint)) return false;
        string style = IconButtonStyleName ?? "button.icon";
        var box = paint.Begin(bounds, style, WidgetPaint.State(enabled, press, selected, hover), ref Part(bounds, style));
        Rect inner = box.Content;
        float side = MathF.Min(inner.Width, inner.Height) * 0.6f;
        Rect icon = new(inner.X + (inner.Width - side) / 2, inner.Y + (inner.Height - side) / 2, side, side);
        Vector4 ink = enabled ? colors.Text : colors.DisabledText;
        Vector4 initial = _constructionStyle.ResolveText(enabled, hover, press);
        Vector4? supplied = WidgetPaint.CallerColor(ink, initial);
        if (!paint.Icon(box, id, icon, ink: supplied)) paint.AtlasIcon(IconAtlas, icon, id, paint.Ink(box, supplied));
        paint.End(box);
        return true;
    }

    private bool DrawThemeStatChip(Rect bounds, string id, LocalizedText label, LocalizedText value,
        SpriteFont? font, GuiStyle colors, float scale)
    {
        if (!WidgetPaint.TryOpen(_batch!, out WidgetPaint paint)) return false;
        string style = StatChipStyleName ?? "badge";
        ref WidgetPart part = ref Part(bounds, style);
        float pad = bounds.Height * 0.18f;
        var box = paint.Begin(bounds, style, StyleState.Rest, ref part, padX: pad, padY: pad);
        Rect inner = box.Content;
        Rect icon = new(inner.X, inner.Y, inner.Height, inner.Height);
        float left = icon.Right + pad;
        Vector4? ink = WidgetPaint.CallerColor(colors.Text, _constructionStyle.Text);
        if (!paint.Icon(box, id, icon, ink: ink)) paint.AtlasIcon(IconAtlas, icon, id, paint.Ink(box, ink));
        if (font is not null)
            paint.Label(box with { Content = inner with { X = left, Width = MathF.Max(0, inner.Right - left) } },
                FormatStatChipText(label.Resolve(), value.Resolve()), ref part, ThemeTextAnchor.Left, scale,
                ink: ink is { } supplied ? (Color)supplied : null);
        paint.End(box);
        return true;
    }

    private bool DrawThemeSlider(Rect bounds, float value, bool enabled, bool hover, bool dragging)
    {
        if (!WidgetPaint.TryOpen(_batch!, out WidgetPaint paint)) return false;
        (float half, float usable) = GuiDraw.SliderGeometry(bounds);
        float trackHeight = MathF.Max(2, bounds.Height * 0.30f);
        Rect track = new(bounds.X + half, bounds.Y + (bounds.Height - trackHeight) / 2, usable, trackHeight);
        value = Math.Clamp(value, 0, 1);
        Rect thumb = new(bounds.X + value * usable, bounds.Y, half * 2, bounds.Height);
        (_themeParts ??= new()).Reserve(3);
        paint.Slider(track, thumb, value, enabled, dragging, hover, false, 1, ref Part(bounds, "slider", 0),
            ref Part(bounds, "slider", 1), ref Part(bounds, "slider", 2));
        return true;
    }
}
