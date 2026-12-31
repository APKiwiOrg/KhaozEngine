using System;
using System.Numerics;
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
    private WidgetPart _themeToast, _themeTimer;
    private Toast? _hovered;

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
            return new(Theme.Width, Theme.MinHeight, Theme.PaddingX, Theme.PaddingY, Theme.Gap, Measurer);
        return new(
            Theme.Width == 200 ? MathF.Max(Theme.Width, metrics.Minimum.X) : Theme.Width,
            Theme.MinHeight == 36 ? MathF.Max(metrics.Minimum.Y, 1) : Theme.MinHeight,
            Theme.PaddingX == 8 && metrics.PadX > 0 ? metrics.PadX : Theme.PaddingX,
            Theme.PaddingY == 6 && metrics.PadY > 0 ? metrics.PadY : Theme.PaddingY,
            Theme.Gap == 4 && metrics.Gap > 0 ? metrics.Gap : Theme.Gap,
            WidgetPaint.PartFont(Measurer as SpriteFont, _themeBatch, style)!);
    }

    private void DrawThemed(SpriteBatch batch, WidgetPaint paint)
    {
        var active = Stack.Active;
        for (int i = 0; i < active.Count; i++)
        {
            Toast toast = active[i];
            Rect bounds = GetToastBounds(i);
            ToastLayout layout = Layout(toast);
            var box = paint.Begin(bounds, ToastStyle(toast.Kind), WidgetPaint.State(hovered: toast == _hovered), ref _themeToast);
            string text = toast.Message.Resolve();
            float height = TextLayout.MeasureWrappedHeight(layout.Font, text, layout.TextWidth);
            TextLayout.DrawWrapped(batch, (SpriteFont)layout.Font, text,
                new(bounds.X + layout.PadX, bounds.Y + (bounds.Height - height) / 2), layout.TextWidth, TextAlign.Left,
                (Color)paint.Ink(box));
            if (!toast.IsSticky)
            {
                string style = TimerStyleName ?? "toast.timer";
                float thickness = Theme.TimerBarHeight == 2 ? MathF.Max(2, paint.Minimum(style).Y) : Theme.TimerBarHeight;
                Rect track = new(bounds.X, bounds.Bottom - thickness, bounds.Width, thickness);
                Rect fill = track with { Width = track.Width * Math.Clamp(toast.Remaining / toast.Duration, 0, 1) };
                paint.ClippedFill(track, fill, style, StyleState.Rest, ref _themeTimer, 1);
            }
            paint.End(box);
        }
    }

    private readonly record struct ToastLayout(float Width, float Minimum, float PadX, float PadY, float Gap, ITextMeasurer Font)
    {
        internal float TextWidth => Width - PadX * 2;
    }
}
