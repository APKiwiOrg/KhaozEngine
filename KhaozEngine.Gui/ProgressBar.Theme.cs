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
    private WidgetPart _themeTrack, _themeFill, _themeFront, _themeMark, _themeLoss;

    /// <summary>The trailing value to draw with bar.loss when it is above Fraction.</summary>
    public float LossFraction { get; set; }

    /// <summary>Moves the trailing value toward Fraction using the bar.loss transition duration.</summary>
    public bool FollowLoss { get; set; }

    private float _followedLoss, _previousFraction, _lossOrigin, _lossDuration;
    private double _lossTime;
    private double? _lossStart;

    internal float TrailingValue(double now, float duration)
    {
        if (!FollowLoss)
        {
            _lossStart = null;
            return float.IsFinite(LossFraction) ? Math.Clamp(LossFraction, 0, 1) : Fraction;
        }

        if (_lossStart is { } start && now >= _lossTime && _lossDuration > 0)
        {
            float share = (float)Math.Clamp((now - start) / _lossDuration, 0, 1);
            _followedLoss = _lossOrigin + (_previousFraction - _lossOrigin) * share;
        }
        if (_lossStart is null || duration <= 0 || Fraction >= _followedLoss)
            _followedLoss = Fraction;
        if (_lossStart is null || now < _lossTime || _previousFraction != Fraction || _lossDuration != duration)
        {
            _lossStart = now;
            _lossOrigin = _followedLoss;
        }
        _previousFraction = Fraction;
        _lossTime = now;
        _lossDuration = duration;
        return _followedLoss;
    }

    internal Rect LossBounds(Rect inner, Rect active, float loss)
    {
        Rect trailing = FillRectFor(inner, loss);
        return FillDirection switch
        {
            FillDirection.LeftToRight => new(active.Right, active.Y, trailing.Right - active.Right, active.Height),
            FillDirection.RightToLeft => new(trailing.X, active.Y, active.X - trailing.X, active.Height),
            FillDirection.TopToBottom => new(active.X, active.Bottom, active.Width, trailing.Bottom - active.Bottom),
            _ => new(active.X, trailing.Y, active.Width, active.Y - trailing.Y),
        };
    }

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
        float loss = FollowLoss ? TrailingValue(paint.Milliseconds, paint.ChangeMilliseconds("bar.loss")) : TrailingValue(0, 0);
        if (loss > Fraction)
            paint.ClippedFill(inner, LossBounds(inner, active, loss), "bar.loss", StyleState.Rest, ref _themeLoss, Opacity);
        if (SegmentCount <= 1)
        {
            paint.ClippedFill(inner, active, fill, StyleState.Rest, ref _themeFill, Opacity, tint);
            if (Fraction is > 0 and < 1)
                paint.BarFront(active, FillDirection, FrontStyleName ?? "bar.front", Opacity, ref _themeFront);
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

}
