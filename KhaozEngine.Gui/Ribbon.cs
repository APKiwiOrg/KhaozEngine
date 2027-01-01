using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.App;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;

namespace KhaozEngine.Gui;

/// <summary>A first-in, first-out ribbon that shows one notification at a time.</summary>
public sealed class Ribbon
{
    private const float Come = .2f, Stay = 4, Go = .2f, Lifetime = Come + Stay + Go;
    private readonly record struct Entry(LocalizedText Title, LocalizedText Text, Texture2D? Picture, string Style);
    private readonly Queue<Entry> _queue = new();
    private float _elapsed;
    private double _themeClock;
    private bool _timedByTheme;
    private WidgetPart _box, _title, _text;

    /// <summary>The caller's ribbon bounds.</summary>
    public Rect Bounds { get; set; }
    /// <summary>The number of notifications, including the active one.</summary>
    public int Count => _queue.Count;

    /// <summary>Queues a localized notification and its optional picture.</summary>
    public void Show(LocalizedText title, LocalizedText text, Texture2D? picture = null, string? styleName = null)
    {
        if (_queue.Count == 0) _timedByTheme = false;
        _queue.Enqueue(new(title, text, picture, styleName ?? "ribbon"));
    }

    /// <summary>Advances the queue with unscaled elapsed seconds.</summary>
    public void Update(float realDt)
    {
        if (!_timedByTheme && float.IsFinite(realDt) && realDt > 0) Advance(realDt, null);
    }

    private void Advance(float realDt, WindowTheme? theme)
    {
        if (_queue.Count == 0) return;
        _elapsed += realDt;
        while (_queue.TryPeek(out var entry))
        {
            var steps = theme?.Steps(entry.Style) ?? default;
            float lifetime = steps.Enabled ? (steps.Exit + steps.Go) / 1000 : Lifetime;
            if (_elapsed < lifetime) break;
            _elapsed -= lifetime;
            _queue.Dequeue();
        }
        if (_queue.Count == 0) _elapsed = 0;
    }

    /// <summary>Draws the current notification.</summary>
    public void Draw(SpriteBatch batch, Texture2D white, SpriteFont font)
    {
        if (!_queue.TryPeek(out var entry)) return;
        if (WidgetPaint.TryOpen(batch, out var paint))
        {
            var theme = paint.HostTheme;
            ThemeSteps steps = theme.Steps(entry.Style);
            if (steps.Enabled && _timedByTheme)
                Advance((float)Math.Max(0, theme.Clock - _themeClock) / 1000, theme);
            _themeClock = theme.Clock;
            if (!_queue.TryPeek(out entry)) { _timedByTheme = false; return; }
            steps = theme.Steps(entry.Style);
            _timedByTheme = steps.Enabled;
            double elapsed = _elapsed * 1000;
            ThemeMotion motion = default;
            motion.Advance(true, 0, steps);
            motion.Advance(true, Math.Min(elapsed, steps.Exit), steps);
            if (steps.Enabled && elapsed >= steps.Exit)
            {
                motion.Advance(false, steps.Exit, steps);
                motion.Advance(false, elapsed, steps);
            }
            bool moving = paint.BeginMotion(Bounds, motion);
            float opacity = steps.Enabled ? 1 : LegacyOpacity;
            var box = paint.Begin(Bounds, entry.Style, StyleState.Rest, ref _box, opacity: opacity, padX: 8, padY: 6);
            var (picture, title, text) = Layout(box.Content, entry.Picture, paint.Gap(entry.Style));
            if (entry.Picture is { } image) paint.ContentPicture(box, picture, image, new(0, 0, 1, 1), Color.White);
            paint.Label(box, title, "text.heading", entry.Title.Resolve(), ref _title, ThemeTextAnchor.Left);
            paint.Label(box, text, "text", entry.Text.Resolve(), ref _text, ThemeTextAnchor.Left);
            paint.End(box);
            if (steps.Flare > 0)
                paint.Flare(box, Math.Max(0, 1 - Math.Abs(2 * (float)(elapsed - steps.Come) / steps.Flare - 1)));
            paint.EndMotion(moving);
            return;
        }

        _timedByTheme = false;
        float legacyOpacity = LegacyOpacity;
        var colors = GuiTheme.Default;
        GuiDraw.Fill(batch, white, Bounds, GuiDraw.WithOpacity(colors.Surface, legacyOpacity));
        Rect content = new(Bounds.X + 8, Bounds.Y + 6, Math.Max(0, Bounds.Width - 16), Math.Max(0, Bounds.Height - 12));
        var (legacyPicture, legacyTitle, legacyText) = Layout(content, entry.Picture, 8);
        batch.SetScissor(Bounds);
        try
        {
            if (entry.Picture is { } source) batch.Draw(source, legacyPicture, new Color(1, 1, 1, legacyOpacity));
            DrawLine(entry.Title, legacyTitle);
            DrawLine(entry.Text, legacyText);
        }
        finally { batch.ClearScissor(); }

        void DrawLine(LocalizedText message, Rect bounds)
        {
            string line = message.Resolve();
            batch.DrawString(font, line, GuiDraw.AlignedTextPos(bounds, font.Measure(line), font.LineHeight, GuiAlign.Left),
                (Color)GuiDraw.WithOpacity(colors.Text, legacyOpacity));
        }
    }

    private float LegacyOpacity => _elapsed < Come || _elapsed >= Come + Stay ? .5f : 1;

    private static (Rect Picture, Rect Title, Rect Text) Layout(Rect bounds, Texture2D? image, float gap)
    {
        float side = image is null ? 0 : Math.Min(bounds.Width, bounds.Height);
        float left = bounds.X + (side > 0 ? side + gap : 0);
        float width = Math.Max(0, bounds.Right - left);
        float line = bounds.Height / 2;
        return (new(bounds.X, bounds.Y, side, side), new(left, bounds.Y, width, line), new(left, bounds.Y + line, width, line));
    }
}
