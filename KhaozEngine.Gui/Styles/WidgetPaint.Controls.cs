using System;
using System.Numerics;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;

namespace KhaozEngine.Gui.Styles;

internal readonly partial struct WidgetPaint
{
    internal void Toggle(Rect bounds, bool on, StyleState state, bool focus, float opacity,
        ref WidgetPart track, ref WidgetPart knob)
    {
        var box = Begin(bounds, "toggle", state, ref track, focus, opacity, padX: 2, padY: 2);
        Rect inner = box.Content;
        float side = MathF.Min(inner.Width, inner.Height);
        var thumb = new Rect(on ? inner.Right - side : inner.X, inner.Y, side, side);
        Box(thumb, "toggle.knob", state, ref knob, opacity: opacity);
        End(box);
    }

    internal void Slider(Rect bounds, Rect thumb, float value, bool enabled, bool dragging, bool hover, bool focus,
        float opacity, ref WidgetPart track, ref WidgetPart fill, ref WidgetPart knob, Vector4? tint = null)
    {
        StyleState bodyState = State(enabled, hovered: hover);
        var box = Begin(bounds, "slider", bodyState, ref track, opacity: opacity);
        Rect area = box.Content;
        var clip = new Rect(area.X, area.Y, area.Width * Math.Clamp(value, 0, 1), area.Height);
        ClippedFill(area, clip, "slider.fill", bodyState, ref fill, opacity, tint);
        Box(thumb, "slider.knob", State(enabled, dragging, hovered: hover), ref knob, opacity: opacity);
        End(box);
        if (focus)
        {
            float x = MathF.Min(bounds.X, thumb.X), y = MathF.Min(bounds.Y, thumb.Y);
            Rect control = new(x, y, MathF.Max(bounds.Right, thumb.Right) - x, MathF.Max(bounds.Bottom, thumb.Bottom) - y);
            _frame.Paint.Boxes.FocusBox(_frame.Units(control), _frame.Assets.Styles.Style("slider"),
                float.IsFinite(opacity) ? Math.Clamp(opacity, 0, 1) : 0);
        }
    }

    internal void ClippedFill(Rect full, Rect clip, string style, StyleState state, ref WidgetPart part, float opacity,
        Vector4? tint = null)
    {
        if (!(clip.Width > 0 && clip.Height > 0)) return;
        BeginClip(clip);
        Box(full, style, state, ref part, opacity: opacity, fill: tint);
        EndClip();
    }

    internal void Button(Rect bounds, string style, string text, StyleState state, float opacity, float scale,
        ref WidgetPart part, bool endsWithDots = false)
    {
        var box = Begin(bounds, style, state, ref part, opacity: opacity);
        Label(box, text, ref part, scale: scale, endsWithDots: endsWithDots);
        End(box);
    }

    internal void FieldText(SpriteFont font, in WidgetBox box, string value, string prefix, bool editing, bool caret,
        bool selected, float scale, ref WidgetPart caretPart, ref WidgetPart selectionPart, string caretStyle,
        string selectionStyle, Vector4? ink = null, Vector4? prefixInk = null, string? caretText = null)
    {
        Rect inner = box.Content;
        if (inner.Width <= 0 || inner.Height <= 0 || scale <= 0 || !float.IsFinite(scale)) return;

        float height = font.LineHeight * scale;
        float y = inner.Y + (inner.Height - height) * 0.5f;
        float prefixWidth = font.Measure(prefix).X * scale;
        float width = font.Measure(value).X * scale;
        float caretWidth = Minimum(caretStyle).X;
        if (caretWidth <= 0) caretWidth = 2;
        float x = inner.X - (editing ? MathF.Max(0, prefixWidth + width + caretWidth - inner.Width) : 0);
        float textX = x + prefixWidth;
        float caretX = textX + (caretText is null ? width : font.Measure(caretText).X * scale);

        BeginClip(inner);
        if (selected)
            Box(new(textX, y, width, height), selectionStyle, StyleState.Rest, ref selectionPart, opacity: box.Draw.Opacity);
        _batch.TryDrawCanvasFont(font, prefix, new(x, y), (Color)Ink(box, prefixInk), scale);
        _batch.TryDrawCanvasFont(font, value, new(textX, y), (Color)Ink(box, ink), scale);
        if (caret)
            Box(new(caretX, y, caretWidth, height), caretStyle, StyleState.Rest, ref caretPart, opacity: box.Draw.Opacity);
        EndClip();
    }

    internal void Lines(SpriteFont font, ReadOnlySpan<char> text, ReadOnlySpan<ColoredTextRun> runs,
        Vector2 origin, float scale, float opacity)
    {
        int offset = 0;
        foreach (var run in runs)
        {
            int length = run.Text?.Length ?? 0;
            if (length == 0) continue;
            int end = offset + length;
            var part = text.Slice(offset, length);
            float x = offset == 0 ? 0 :
                (font.Measure(text[..end]).X - font.Measure(part).X) * scale;
            Line(font, part, origin + new Vector2(x, 0), GuiDraw.WithOpacity(run.Color, opacity), scale);
            offset = end;
        }
    }

    internal void Line(SpriteFont font, ReadOnlySpan<char> text, Vector2 origin, Vector4 ink, float scale)
    {
        if (scale > 0 && float.IsFinite(scale))
            _batch.TryDrawCanvasFont(font, text, origin, (Color)ink, scale);
    }
}
