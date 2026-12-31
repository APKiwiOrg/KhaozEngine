using System;
using System.Numerics;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;

namespace KhaozEngine.Gui;

public sealed partial class ProgressBar
{
    /// <summary>The track style name in the canvas theme, defaulting to bar.</summary>
    public string? StyleName { get; set; }

    /// <summary>The fill style name in the canvas theme, defaulting to bar.fill.</summary>
    public string? FillStyleName { get; set; }

    /// <summary>The fill edge style name in the canvas theme, defaulting to bar.front.</summary>
    public string? FrontStyleName { get; set; }

    /// <summary>The divider style name in the canvas theme, defaulting to bar.mark.</summary>
    public string? MarkStyleName { get; set; }

    private readonly Vector4 _defaultFill = GuiTheme.Default.Accent, _defaultInk = GuiTheme.Default.Text;
    private WidgetPart _themeTrack, _themeFill, _themeFront, _themeMark;

    private void DrawThemed(WidgetPaint paint)
    {
        if (Opacity <= 0) return;
        string style = StyleName ?? "bar";
        var track = paint.Begin(Bounds, style, StyleState.Rest, ref _themeTrack, opacity: Opacity);
        string fill = FillStyleName ?? "bar.fill";
        bool ownInsets = Style.Skin is not null || Style.BorderThickness != GuiStyle.Default.BorderThickness;
        Rect inner = ownInsets ? InnerBounds : paint.HasPicture(fill) ? Bounds : track.Content;
        Rect active = FillRectFor(inner, Fraction);
        Vector4? tint = WidgetPaint.CallerColor(FillColor, _defaultFill);
        if (SegmentCount <= 1)
        {
            paint.ClippedFill(inner, active, fill, StyleState.Rest, ref _themeFill, Opacity, tint);
            DrawFront(paint, active);
        }
        else
        {
            float gap = SegmentSpacing == 2 ? paint.Gap(MarkStyleName ?? "bar.mark") : SegmentSpacing;
            PaintSegments(paint, inner, active, fill, MathF.Max(0, gap), tint);
        }
        if (OverlayText is { } text)
            paint.Label(track, text.Resolve(), ref _themeTrack, scale: OverlayTextScale,
                ink: OverlayTextColor == _defaultInk ? null : (Color)OverlayTextColor);
        paint.End(track);
    }

    private void PaintSegments(WidgetPaint paint, Rect inner, Rect active, string fill, float gap, Vector4? tint)
    {
        bool discrete = SegmentFillMode == SegmentFillMode.Discrete;
        int count = discrete ? FilledSegmentCount : SegmentCount;
        for (int i = 0; i < count; i++)
        {
            Rect segment = SegmentRect(inner, i, SegmentCount, gap);
            paint.ClippedFill(inner, discrete ? segment : Intersect(segment, active), fill, StyleState.Rest,
                ref _themeFill, Opacity, tint);
        }
        if (gap <= 0) return;
        paint.BeginClip(inner);
        for (int i = 0; i < SegmentCount - 1; i++)
        {
            Rect a = SegmentRect(inner, i, SegmentCount, gap);
            Rect b = SegmentRect(inner, i + 1, SegmentCount, gap);
            Rect mark = IsHorizontal ? new(MathF.Min(a.Right, b.Right), inner.Y, gap, inner.Height)
                : new(inner.X, MathF.Min(a.Bottom, b.Bottom), inner.Width, gap);
            paint.Box(mark, MarkStyleName ?? "bar.mark", StyleState.Rest, ref _themeMark, opacity: Opacity);
        }
        paint.EndClip();
    }

    private void DrawFront(WidgetPaint paint, Rect fill)
    {
        if (!(Fraction > 0 && Fraction < 1)) return;
        string style = FrontStyleName ?? "bar.front";
        Vector2 size = paint.IntrinsicSize(style);
        if (size.X <= 0 || size.Y <= 0) return;
        Vector2 center = FillDirection switch
        {
            FillDirection.LeftToRight => new(fill.Right, fill.Y + fill.Height / 2),
            FillDirection.RightToLeft => new(fill.X, fill.Y + fill.Height / 2),
            FillDirection.TopToBottom => new(fill.X + fill.Width / 2, fill.Bottom),
            _ => new(fill.X + fill.Width / 2, fill.Y),
        };
        paint.Box(new(center.X - size.X / 2, center.Y - size.Y / 2, size.X, size.Y), style,
            StyleState.Rest, ref _themeFront, opacity: Opacity);
    }
}
