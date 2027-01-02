using System;
using System.Numerics;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;

namespace KhaozEngine.Gui.Styles;

internal readonly partial struct WidgetPaint
{
    internal void Toggle(Rect bounds, bool on, StyleState state, bool focus, float opacity,
        ref WidgetPart track, ref WidgetPart knob, Vector4? fill = null, Vector4? border = null, Vector4? thumbTint = null)
    {
        var box = Begin(bounds, "toggle", state, ref track, focus, opacity, fill, padX: 2, padY: 2);
        box = Border(box, border);
        Rect inner = box.Content;
        float side = MathF.Min(inner.Width, inner.Height);
        var thumb = new Rect(on ? inner.Right - side : inner.X, inner.Y, side, side);
        Box(thumb, "toggle.knob", state, ref knob, opacity: opacity, fill: thumbTint);
        End(box);
    }

    internal void Slider(Rect bounds, Rect thumb, float value, bool enabled, bool dragging, bool hover, bool focus,
        float opacity, ref WidgetPart track, ref WidgetPart fill, ref WidgetPart knob, Vector4? tint = null,
        Vector4? trackTint = null, Vector4? border = null, Vector4? thumbTint = null)
    {
        StyleState bodyState = State(enabled, hovered: hover);
        var box = Begin(bounds, "slider", bodyState, ref track, opacity: opacity, fill: trackTint);
        box = Border(box, border);
        Rect area = box.Content;
        var clip = new Rect(area.X, area.Y, area.Width * Math.Clamp(value, 0, 1), area.Height);
        ClippedFill(area, clip, "slider.fill", bodyState, ref fill, opacity, tint);
        Box(thumb, "slider.knob", State(enabled, dragging, hovered: hover), ref knob, opacity: opacity, fill: thumbTint);
        End(box);
        if (focus)
        {
            float x = MathF.Min(bounds.X, thumb.X), y = MathF.Min(bounds.Y, thumb.Y);
            Rect control = new(x, y, MathF.Max(bounds.Right, thumb.Right) - x, MathF.Max(bounds.Bottom, thumb.Bottom) - y);
            _frame.Paint.Boxes.FocusBox(_frame.Units(control), _frame.Assets.Styles.Style("slider"),
                float.IsFinite(opacity) ? Math.Clamp(opacity, 0, 1) : 0);
        }
    }

    internal void BarFront(Rect fill, FillDirection direction, string style, float opacity, ref WidgetPart part)
    {
        Vector2 minimum = Minimum(style);
        Vector2 size = minimum.X > 0 ? minimum : IntrinsicSize(style);
        if (size.X <= 0) return;
        bool horizontal = direction is FillDirection.LeftToRight or FillDirection.RightToLeft;
        if (size.Y <= 0) size.Y = horizontal ? fill.Height : fill.Width;
        if (!horizontal) size = new(size.Y, size.X);
        Vector2 center = direction switch
        {
            FillDirection.LeftToRight => new(fill.Right, fill.Y + fill.Height / 2),
            FillDirection.RightToLeft => new(fill.X, fill.Y + fill.Height / 2),
            FillDirection.TopToBottom => new(fill.X + fill.Width / 2, fill.Bottom),
            _ => new(fill.X + fill.Width / 2, fill.Y),
        };
        Box(new(center.X - size.X / 2, center.Y - size.Y / 2, size.X, size.Y), style,
            StyleState.Rest, ref part, opacity: opacity);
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
        ref WidgetPart part, bool endsWithDots = false, string? icon = null)
    {
        var box = Begin(bounds, style, state, ref part, opacity: opacity);
        Rect content = box.Content;
        var font = Font(null, style, state: state);
        Vector2 units = FontUnits;
        bool hasIcon = icon is { Length: > 0 };
        float side = hasIcon ? MathF.Min(MathF.Min(content.Width, content.Height), font.Ascent * scale * units.Y) : 0;
        float gap = side > 0 && text.Length != 0 ? MathF.Min(Gap(style), MathF.Max(0, content.Width - side)) : 0;
        float labelWidth = font.Measure(text).X * scale * units.X;
        float desired = side + gap + labelWidth;
        if (desired > content.Width)
            content = WidgetMetrics.FitSides(bounds, content, desired, 4 * PassUnits.X);
        box = box with { Content = content };
        float width = MathF.Min(content.Width, desired);
        float x = content.X + (content.Width - width) / 2;
        if (side > 0 && Icon(box, icon!, new(x, content.Y, side, content.Height)))
        {
            endsWithDots = !WidgetMetrics.LabelFits(desired, content.Width);
            box = box with { Content = new(x + side + gap, content.Y,
                endsWithDots ? width - side - gap : labelWidth, content.Height) };
        }
        else if (WidgetMetrics.LabelFits(labelWidth, content.Width))
            box = box with { Content = content with { Width = MathF.Max(content.Width, labelWidth) } };
        else
            endsWithDots = true;
        Label(box, text, ref part, scale: scale, endsWithDots: endsWithDots);
        End(box);
    }

    internal void FieldText(SpriteFont font, in WidgetBox box, string value, string prefix, bool editing, bool caret,
        bool selected, float scale, ref WidgetPart caretPart, ref WidgetPart selectionPart, string caretStyle,
        string selectionStyle, Vector4? ink = null, Vector4? prefixInk = null, string? caretText = null, Vector4? caretInk = null)
    {
        Rect inner = box.Content;
        if (inner.Width <= 0 || inner.Height <= 0 || scale <= 0 || !float.IsFinite(scale)) return;

        float height = font.LineHeight * scale;
        float y = inner.Y + (inner.Height - height) * 0.5f;
        float prefixWidth = font.Measure(prefix).X * scale;
        float width = font.Measure(value).X * scale;
        float caretWidth = Minimum(caretStyle).X;
        if (caretWidth <= 0) caretWidth = 2;
        float advance = caretText is null ? width : font.Measure(caretText).X * scale;
        float x = inner.X - (editing ? MathF.Max(0, prefixWidth + advance + caretWidth - inner.Width) : 0);
        float textX = x + prefixWidth;
        float caretX = textX + advance;

        BeginClip(inner);
        if (selected)
            Box(new(textX, y, width, height), selectionStyle, StyleState.Rest, ref selectionPart, opacity: box.Draw.Opacity);
        Line(font, prefix, new(x, y), Ink(box, prefixInk), scale);
        Line(font, value, new(textX, y), Ink(box, ink), scale);
        if (caret)
            Box(new(caretX, y, caretWidth, height), caretStyle, StyleState.Rest, ref caretPart, opacity: box.Draw.Opacity, fill: caretInk);
        EndClip();
    }

    internal void Lines(SpriteFont font, ReadOnlySpan<char> text, ReadOnlySpan<ColoredTextRun> runs,
        Vector2 origin, float scale, float opacity, Vector4 defaultInk = default, Vector4 muted = default,
        Vector4 accent = default, Vector4? replacement = null)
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
            Vector4 color = run.Color;
            if (replacement is { } themed &&
                (color == defaultInk || muted.W > 0 && color == muted || accent.W > 0 && color == accent))
                color = themed;
            Line(font, part, origin + new Vector2(x, 0), GuiDraw.WithOpacity(color, opacity), scale);
            offset = end;
        }
    }

    internal void Line(SpriteFont font, ReadOnlySpan<char> text, Vector2 origin, Vector4 ink, float scale)
    {
        if (!(scale > 0 && float.IsFinite(scale)) || text.IsEmpty || ink.W <= 0) return;
        if (font.CanvasSource is ThemeFontSource source)
        {
            var metrics = source.Get();
            float yScale = _frame.Space.Scale.Y;
            float offset = _frame.Space.Offset.Y;
            float baseline = ThemeTextFormat.BaselineAt(origin.Y * (double)yScale + offset, source.Baseline * scale * yScale, 1);
            origin.Y = (baseline - metrics.Ascent * scale * yScale - offset) / yScale;
        }
        _batch.TryDrawCanvasFont(font, text, origin, (Color)ink, scale);
    }
}
