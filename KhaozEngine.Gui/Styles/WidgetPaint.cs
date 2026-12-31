using System;
using System.Numerics;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;

namespace KhaozEngine.Gui.Styles;

internal struct WidgetPart
{
    internal ThemeTransition Transition;
    internal ThemeTextLayout Layout => _layout ??= new();
    private ThemeTextLayout? _layout;
}

internal readonly record struct WidgetBox(ThemeBox Draw, Rect Content)
{
    internal Rect Bounds { get; init; }
}

internal readonly partial struct WidgetPaint
{
    private readonly SpriteBatch _batch;
    private readonly ThemeFrame _frame;

    private WidgetPaint(SpriteBatch batch, ThemeFrame frame)
    {
        _batch = batch;
        _frame = frame;
    }

    internal static bool TryOpen(SpriteBatch batch, out WidgetPaint paint)
    {
        if (WindowTheme.TryOpen(batch, out ThemeFrame frame))
        {
            paint = new(batch, frame);
            return true;
        }
        paint = default;
        return false;
    }

    internal static StyleState State(bool enabled = true, bool pressed = false, bool selected = false, bool hovered = false) =>
        !enabled ? StyleState.Disabled : pressed ? StyleState.Pressed : selected ?
        (hovered ? StyleState.SelectedHover : StyleState.Selected) : hovered ? StyleState.Hover : StyleState.Rest;

    internal static WindowTheme? FindTheme(SpriteFont? font, SpriteBatch? lastBatch = null) =>
        (lastBatch is null ? font?.Surface?.FrameTheme : lastBatch.FrameTheme) as WindowTheme;

    internal static SpriteFont? PartFont(SpriteFont? font, SpriteBatch? lastBatch, string style, StyleState state = StyleState.Rest)
    {
        if (FindTheme(font, lastBatch) is not { } theme) return font;
        ThemePass pass = font?.CanvasSource is ThemeFontSource source ? source.Pass : ThemePass.Default;
        return theme.PartFont(style, pass, state: state);
    }

    internal static SpriteFont? TextFont(SpriteFont? font, SpriteBatch? lastBatch, string style)
    {
        if (FindTheme(font, lastBatch) is not { } theme) return font;
        ThemePass pass = font?.CanvasSource is ThemeFontSource source ? source.Pass : ThemePass.Default;
        return theme.Font(style, pass);
    }

    internal static int FontRevision(ITextMeasurer measurer) =>
        measurer is SpriteFont { CanvasSource: ThemeFontSource source } ? source.Revision : 0;

    internal static float Spacing(string style, SpriteFont? font, SpriteBatch? batch)
    {
        if (FindTheme(font, batch) is not { } theme) return 0;
        ThemePass pass = font?.CanvasSource is ThemeFontSource source ? source.Pass : ThemePass.Default;
        return theme.Assets.Styles.Look(theme.Assets.Styles.Style(style), StyleState.Rest).Gap *
            theme.Factor / theme.PassScales.PixelsPerUnit(pass);
    }

    internal Rect Content(Rect bounds, string style, float fallbackX = 0, float fallbackY = 0, StyleState state = StyleState.Rest) =>
        Inset(bounds, _frame.Assets.Styles.Look(_frame.Assets.Styles.Style(style), state),
            PassUnits, fallbackX, fallbackY);

    internal static Rect Content(Rect bounds, string style, SpriteFont? font, SpriteBatch? lastBatch, float fallbackX, float fallbackY,
        bool multiline = false, StyleState state = StyleState.Rest)
    {
        if (FindTheme(font, lastBatch) is not { } theme)
            return Inset(bounds, default, Vector2.One, fallbackX, fallbackY);
        ThemePass pass = font?.CanvasSource is ThemeFontSource source ? source.Pass : ThemePass.Default;
        float units = theme.Factor / theme.PassScales.PixelsPerUnit(pass);
        return Inset(bounds, theme.Assets.Styles.Look(theme.Assets.Styles.Style(style), state),
            new(units), fallbackX, fallbackY, multiline);
    }

    private Vector2 PassUnits => new Vector2(_frame.Assets.DrawingFactor) / _frame.Space.Scale;

    private static Rect Inset(Rect bounds, in StyleLook look, Vector2 units, float fallbackX, float fallbackY, bool multiline = false)
    {
        float left = !look.HasPad ? fallbackX : look.Pad.Left * units.X;
        float top = !look.HasPad ? fallbackY : look.Pad.Top * units.Y;
        float right = !look.HasPad ? fallbackX : look.Pad.Right * units.X;
        float bottom = !look.HasPad ? fallbackY : look.Pad.Bottom * units.Y;
        if (multiline)
        {
            float side = !look.HasPad ? fallbackX : MathF.Max(look.Pad.Left, look.Pad.Right) * units.Y;
            top = MathF.Max(top, side);
            bottom = MathF.Max(bottom, side);
        }
        return new(bounds.X + left, bounds.Y + top,
            MathF.Max(0, bounds.Width - left - right), MathF.Max(0, bounds.Height - top - bottom));
    }

    internal Vector2 Minimum(string style) =>
        _frame.Assets.Styles.Look(_frame.Assets.Styles.Style(style), StyleState.Rest).Min * PassUnits;

    internal bool HasPicture(string style) =>
        _frame.Assets.Styles.Look(_frame.Assets.Styles.Style(style), StyleState.Rest).Picture.Count != 0;

    internal Vector2 IntrinsicSize(string style)
    {
        ThemeAssets assets = _frame.Assets;
        ref readonly StyleLook look = ref assets.Styles.Look(assets.Styles.Style(style), StyleState.Rest);
        Vector2 size = look.Min * PassUnits;
        foreach (PlacedPicture picture in assets.Styles.Table.Pictures(look.Picture))
        {
            ref readonly ThemeAtlasImage image = ref assets.Atlas.Image(picture.Picture);
            Vector2 inner = assets.Atlas.Layout(image, assets.DrawingFactor).Inner / _frame.Space.Scale;
            size = Vector2.Max(size, inner);
        }
        return size;
    }

    internal float Gap(string style) =>
        _frame.Assets.Styles.Look(_frame.Assets.Styles.Style(style), StyleState.Rest).Gap * PassUnits.X;

    internal WidgetBox Begin(Rect bounds, string style, StyleState state, ref WidgetPart part,
        bool focus = false, float opacity = 1, Vector4? fill = null, float padX = 0, float padY = 0, bool window = false) =>
        new(_frame.Paint.Boxes.BeginBox(_frame.Units(bounds), _frame.Assets.Styles.Style(style), state,
                ref part.Transition, focus, window, opacity: float.IsFinite(opacity) ? Math.Clamp(opacity, 0, 1) : 0, fill: fill),
            Content(bounds, style, padX, padY, state)) { Bounds = bounds };

    internal void End(in WidgetBox box) => _frame.Paint.Boxes.EndBox(box.Draw);

    internal void Box(Rect bounds, string style, StyleState state, ref WidgetPart part,
        bool focus = false, float opacity = 1, Vector4? fill = null) =>
        End(Begin(bounds, style, state, ref part, focus, opacity, fill));

    internal void Label(in WidgetBox box, string value, ref WidgetPart part,
        ThemeTextAnchor anchor = ThemeTextAnchor.Centre, float scale = 1, Color? ink = null, bool wrap = false, bool endsWithDots = false) =>
        _frame.Paint.Text.Label(_frame.Assets, box.Draw, value, _frame.Units(box.Content), part.Layout,
            anchor, ink, maxLines: wrap ? int.MaxValue : 1, wrap: wrap, scale: scale, stableMetrics: true, endsWithDots: endsWithDots);

    internal SpriteFont Font(SpriteFont? font, string style, bool equalFigures = false, StyleState state = StyleState.Rest)
    {
        WindowTheme theme = (WindowTheme)_batch.FrameTheme!;
        ThemePass pass = font?.CanvasSource is ThemeFontSource source ? source.Pass : ThemePass.Default;
        return theme.PartFont(style, pass, equalFigures, state);
    }

    internal Vector4 Ink(in WidgetBox box, Vector4? supplied = null)
    {
        ThemeBox draw = box.Draw;
        ThemeStyles styles = _frame.Assets.Styles;
        Vector4 ink = supplied ?? ThemeInk.Blend(styles.Look(draw.Style, draw.Blend.From).Ink,
            styles.Look(draw.Style, draw.Blend.To).Ink, draw.Blend.Share);
        return ThemeBoxPaint.WithAlpha(ink, draw.Opacity);
    }

    internal bool Icon(in WidgetBox box, string name, Rect bounds, Vector4? tint = null, Vector4? ink = null)
    {
        ThemeStyles styles = _frame.Assets.Styles;
        if (styles.Theme.Letter(name) == Theme.NoLetter) return false;
        IconNumber icon = styles.Icon(name);
        Vector4 units = _frame.Units(bounds);
        float side = MathF.Min(units.Z, units.W);
        _frame.Paint.Icons.Icon(_frame.Assets, box.Draw, icon,
            new(units.X + (units.Z - side) / 2, units.Y + (units.W - side) / 2), side, tint, ink);
        return true;
    }

    internal void BeginClip(Rect bounds) =>
        _frame.Paint.Boxes.BeginScroll(_frame.Units(bounds with { Width = MathF.Max(0, bounds.Width), Height = MathF.Max(0, bounds.Height) }));

    internal void EndClip() => _frame.Paint.Boxes.EndScroll();

    internal static ThemeTextAnchor Anchor(GuiAlign align) => align switch
    {
        GuiAlign.Left => ThemeTextAnchor.Left,
        GuiAlign.Right => ThemeTextAnchor.Right,
        _ => ThemeTextAnchor.Centre,
    };

    internal static Vector4? CallerColor(Vector4 value, Vector4 initial) => value == initial ? null : value;
}
