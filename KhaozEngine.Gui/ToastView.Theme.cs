using System;
using System.Collections.Generic;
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
    private readonly List<ToastPaint> _notices = [];

    private sealed class ToastPaint
    {
        internal WidgetPart Body;
        internal WidgetPart Timer;
        internal ThemeMotion Motion;
        internal Toast Notice = null!;
        internal Rect Bounds;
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
        var font = WidgetPaint.PartFont(Measurer as SpriteFont, _themeBatch, style)!;
        var face = font.CanvasSource!.Get();
        var theme = WidgetPaint.FindTheme(Measurer as SpriteFont, _themeBatch)!;
        float icon = toast.Icon is { } name && theme.Assets.Styles.Theme.Letter(name) != Styles.Theme.NoLetter
            ? face.Format.Size / face.PixelsPerUnit : 0;
        return new(
            Theme.Width == 200 ? MathF.Max(Theme.Width, metrics.Minimum.X) : Theme.Width,
            Theme.MinHeight == 36 ? MathF.Max(metrics.Minimum.Y, 1) : Theme.MinHeight,
            pad,
            Theme.Gap == 4 && metrics.Gap > 0 ? metrics.Gap : Theme.Gap,
            font, icon, icon > 0 ? metrics.Gap : 0);
    }

    private void DrawThemed(WidgetPaint paint)
    {
        var active = Stack.Active;
        var theme = paint.HostTheme;
        for (int i = _notices.Count - 1; i >= 0; i--)
        {
            ToastPaint part = _notices[i];
            if (IsActive(active, part.Notice)) continue;
            part.Motion.Advance(false, theme.Clock, theme.Steps(ToastStyle(part.Notice.Kind)));
            if (part.Motion.Share > 0) DrawNotice(paint, part, part.Notice, part.Bounds, moving: true, hovered: false);
            else _notices.RemoveAt(i);
        }
        for (int i = 0; i < active.Count; i++)
        {
            Toast toast = active[i];
            Rect bounds = GetToastBounds(i);
            var steps = theme.Steps(ToastStyle(toast.Kind));
            ToastPaint? retained = null;
            if (steps.Enabled && toast.Key is { } key)
                foreach (ToastPaint old in _notices)
                    if (old.Notice.Key == key) { retained = old; break; }
            ToastPaint part = retained ?? _parts.GetValue(toast, static _ => new());
            if (steps.Enabled)
            {
                if (!_notices.Contains(part)) _notices.Add(part);
                (part.Notice, part.Bounds) = (toast, bounds);
                part.Motion.Advance(true, theme.Clock, steps);
            }
            DrawNotice(paint, part, toast, bounds, steps.Enabled, toast == _hovered && paint.Current(_themeUpdate));
        }
    }

    private static bool IsActive(IReadOnlyList<Toast> active, Toast notice)
    {
        for (int i = 0; i < active.Count; i++)
            if (active[i] == notice || notice.Key is { } key && active[i].Key == key) return true;
        return false;
    }

    private void DrawNotice(WidgetPaint paint, ToastPaint part, Toast toast, Rect bounds, bool moving, bool hovered)
    {
        bool layered = moving && paint.BeginMotion(bounds, part.Motion);
        try
        {
            ToastLayout layout = Layout(toast);
            var box = paint.Begin(bounds, ToastStyle(toast.Kind), WidgetPaint.State(hovered: hovered), ref part.Body);
            string text = toast.Message.Resolve();
            Rect content = new(bounds.X + layout.Pad.X + layout.IconWidth, bounds.Y + layout.Pad.Y,
                layout.TextWidth, Math.Max(0, bounds.Height - layout.Vertical));
            if (layout.IconSize > 0)
            {
                float block = MeasureToastText(toast, layout);
                paint.Icon(box, toast.Icon!, new(content.X - layout.IconWidth,
                    content.Y + (content.Height - block) / 2, layout.IconSize, layout.Font.LineHeight));
            }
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
        catch { paint.CancelMotion(layered); throw; }
        paint.EndMotion(layered);
    }

    private readonly record struct ToastLayout(float Width, float Minimum, Vector4 Pad, float Gap, ITextMeasurer Font,
        float IconSize = 0, float IconGap = 0)
    {
        internal float IconWidth => IconSize + IconGap;
        internal float TextWidth => Width - Pad.X - Pad.Z - IconWidth;
        internal float Vertical => Pad.Y + Pad.W;
    }
}
