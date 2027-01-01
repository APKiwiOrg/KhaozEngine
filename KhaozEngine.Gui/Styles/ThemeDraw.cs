using System;
using System.Numerics;
using KhaozEngine.App;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;

namespace KhaozEngine.Gui.Styles;

/// <summary>The visual state of a themed widget.</summary>
public enum WidgetState
{
    /// <summary>The widget is idle.</summary>
    Rest,
    /// <summary>The pointer is over the widget.</summary>
    Hover,
    /// <summary>The widget is held down.</summary>
    Pressed,
    /// <summary>The widget is selected.</summary>
    Selected,
    /// <summary>The pointer is over a selected widget.</summary>
    SelectedHover,
    /// <summary>The widget is unavailable.</summary>
    Disabled,
}

/// <summary>A caller-managed transition between two widget states.</summary>
public readonly record struct WidgetBlend(WidgetState From, WidgetState To, float Share)
{
    internal ThemeBlend Resolve()
    {
        StyleState from = ThemeDraw.State(From);
        StyleState to = ThemeDraw.State(To);
        return new(from, to, Share > 0 ? to : from, float.IsFinite(Share) ? Math.Clamp(Share, 0, 1) : 0);
    }
}

/// <summary>Draws themed parts within the current sprite batch pass.</summary>
public static class ThemeDraw
{
    /// <summary>Draws a box in one state and reports whether a theme handled it.</summary>
    public static bool Box(SpriteBatch batch, Rect bounds, string style, WidgetState state = WidgetState.Rest,
        bool focused = false, float opacity = 1) =>
        Box(batch, bounds, style, new WidgetBlend(state, state, 1), focused, opacity);

    /// <summary>Draws a box with a caller-managed transition and reports whether a theme handled it.</summary>
    public static bool Box(SpriteBatch batch, Rect bounds, string style, WidgetBlend blend, bool focused = false, float opacity = 1)
    {
        if (!WidgetPaint.TryOpen(batch, out var paint)) return false;
        paint.Box(bounds, style, blend.Resolve(), focused, opacity);
        return true;
    }

    /// <summary>Draws localized text in the named text style and reports whether a theme handled it.</summary>
    public static bool Text(SpriteBatch batch, Rect bounds, string textStyle, LocalizedText text, GuiAlign align = GuiAlign.Left,
        Color? color = null)
    {
        if (!WidgetPaint.TryOpen(batch, out var paint)) return false;
        paint.Text(bounds, textStyle, text.Resolve(), WidgetPaint.Anchor(align), color);
        return true;
    }

    /// <summary>Draws a label using the box style's text and ink for the given state.</summary>
    public static bool Label(SpriteBatch batch, Rect bounds, string style, WidgetState state, LocalizedText text,
        GuiAlign align = GuiAlign.Center)
    {
        if (!WidgetPaint.TryOpen(batch, out var paint)) return false;
        paint.DirectLabel(bounds, style, State(state), text.Resolve(), WidgetPaint.Anchor(align));
        return true;
    }

    /// <summary>Draws a themed icon and reports whether it was available.</summary>
    public static bool Icon(SpriteBatch batch, Rect bounds, string name, GuiAlign align = GuiAlign.Center, Color? color = null) =>
        WidgetPaint.TryOpen(batch, out var paint) && paint.DirectIcon(bounds, name, align, color);

    /// <summary>Draws a themed key sign and returns its bounds, or an empty rectangle without a theme.</summary>
    public static Rect Key(SpriteBatch batch, Vector2 position, LocalizedText text) =>
        WidgetPaint.TryOpen(batch, out var paint) ? paint.Key(position, text.Resolve()) : default;

    /// <summary>Draws a themed box with an image affected by the style's content colours.</summary>
    public static bool Picture(SpriteBatch batch, Rect bounds, string style, WidgetState state,
        Texture2D texture, Vector4 source, Color tint) =>
        Picture(batch, bounds, style, state, texture, source, tint, null);

    /// <summary>Draws a themed box with an image placed at the supplied bounds or the style's content bounds.</summary>
    public static bool Picture(SpriteBatch batch, Rect bounds, string style, WidgetState state,
        Texture2D texture, Vector4 source, Color tint, Rect? pictureBounds)
    {
        if (!WidgetPaint.TryOpen(batch, out var paint)) return false;
        WidgetPart part = default;
        var box = paint.Begin(bounds, style, State(state), ref part);
        paint.ContentPicture(box, pictureBounds ?? box.Content, texture, source, tint);
        paint.End(box);
        return true;
    }

    internal static StyleState State(WidgetState state) => state switch
    {
        WidgetState.Rest => StyleState.Rest,
        WidgetState.Hover => StyleState.Hover,
        WidgetState.Pressed => StyleState.Pressed,
        WidgetState.Selected => StyleState.Selected,
        WidgetState.SelectedHover => StyleState.SelectedHover,
        WidgetState.Disabled => StyleState.Disabled,
        _ => throw new ArgumentOutOfRangeException(nameof(state)),
    };
}
