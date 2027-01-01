using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;

namespace KhaozEngine.Gui;

public sealed partial class ToastView
{
    /// <summary>The notification style name in the canvas theme, with a default for each kind.</summary>
    public string? StyleName { get; set; }

    /// <summary>The countdown style name in the canvas theme, defaulting to toast.timer.</summary>
    public string? TimerStyleName { get; set; }

    private SpriteBatch? _themeBatch;
    private readonly ConditionalWeakTable<Toast, ToastPaint> _parts = new();

    private sealed class ToastPaint
    {
        internal WidgetPart Body;
        internal WidgetPart Timer;
    }
    private Toast? _hovered;
    private WidgetFrameState _themeUpdate;

    private string ToastStyle(ToastKind kind) => StyleName ?? (kind switch
    {
        ToastKind.Warning => "toast.warning",
        ToastKind.Danger => "toast.danger",
        _ => "toast",
    });

    private ToastLayout Layout(Toast toast)
    {
        string style = ToastStyle(toast.Kind);
        if (!WidgetMetrics.TryGet(Measurer as SpriteFont, _themeBatch, style, out var metrics))
            return new(Theme.Width, Theme.MinHeight, new(Theme.PaddingX, Theme.PaddingY, Theme.PaddingX, Theme.PaddingY), Theme.Gap, Measurer);
        Vector4 pad = new(Theme.PaddingX, Theme.PaddingY, Theme.PaddingX, Theme.PaddingY);
        if (metrics.HasPad && Theme.PaddingX == 8) { pad.X = metrics.Pad.X; pad.Z = metrics.Pad.Z; }
        if (metrics.HasPad && Theme.PaddingY == 6) { pad.Y = metrics.Pad.Y; pad.W = metrics.Pad.W; }
        return new(
            Theme.Width == 200 ? MathF.Max(Theme.Width, metrics.Minimum.X) : Theme.Width,
            Theme.MinHeight == 36 ? MathF.Max(metrics.Minimum.Y, 1) : Theme.MinHeight,
            pad,
            Theme.Gap == 4 && metrics.Gap > 0 ? metrics.Gap : Theme.Gap,
            WidgetPaint.PartFont(Measurer as SpriteFont, _themeBatch, style)!);
    }

    private void DrawThemed(WidgetPaint paint)
    {
        var active = Stack.Active;
        for (int i = 0; i < active.Count; i++)
        {
            Toast toast = active[i];
            Rect bounds = GetToastBounds(i);
            ToastLayout layout = Layout(toast);
            ToastPaint part = _parts.GetValue(toast, static _ => new());
            var box = paint.Begin(bounds, ToastStyle(toast.Kind), WidgetPaint.State(hovered: toast == _hovered && paint.Current(_themeUpdate)), ref part.Body);
            string text = toast.Message.Resolve();
            Rect content = new(bounds.X + layout.Pad.X, bounds.Y + layout.Pad.Y, layout.TextWidth,
                Math.Max(0, bounds.Height - layout.Vertical));
            paint.Label(box with { Content = content }, text, ref part.Body, ThemeTextAnchor.Left, wrap: true);
            if (!toast.IsSticky)
            {
                string style = TimerStyleName ?? "toast.timer";
                float thickness = Theme.TimerBarHeight == 2 ? MathF.Max(2, paint.Minimum(style).Y) : Theme.TimerBarHeight;
                Rect track = new(bounds.X, bounds.Bottom - thickness, bounds.Width, thickness);
                Rect fill = track with { Width = track.Width * Math.Clamp(toast.Remaining / toast.Duration, 0, 1) };
                paint.ClippedFill(track, fill, style, StyleState.Rest, ref part.Timer, 1);
            }
            paint.End(box);
        }
    }

    private readonly record struct ToastLayout(float Width, float Minimum, Vector4 Pad, float Gap, ITextMeasurer Font)
    {
        internal float TextWidth => Width - Pad.X - Pad.Z;
        internal float Vertical => Pad.Y + Pad.W;
    }
}
