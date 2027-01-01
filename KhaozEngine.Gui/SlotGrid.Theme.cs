using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;

namespace KhaozEngine.Gui;

public sealed partial class SlotGrid
{
    /// <summary>The occupied slot style name in the canvas theme, defaulting to slot.</summary>
    public string? StyleName { get; set; }

    /// <summary>The grid background style, defaulting to slots.</summary>
    public string? GroundStyleName { get; set; }

    /// <summary>The optional box style behind the count.</summary>
    public string? AmountStyleName { get; set; }

    /// <summary>The empty slot style name in the canvas theme, defaulting to slot.empty.</summary>
    public string? EmptyStyleName { get; set; }

    /// <summary>The drop target style name in the canvas theme, defaulting to slot.drop.</summary>
    public string? DropStyleName { get; set; }

    /// <summary>The count text style name in the canvas theme, defaulting to slot.count.</summary>
    public string? CountStyleName { get; set; }

    /// <summary>The key text style name in the canvas theme, defaulting to slot.key.</summary>
    public string? KeyStyleName { get; set; }

    /// <summary>The cooldown style name in the canvas theme, defaulting to slot.cooldown.</summary>
    public string? CooldownStyleName { get; set; }

    /// <summary>The window theme to use for layout before the first draw.</summary>
    public WindowTheme? Theme { get; set; }

    private SpriteBatch? _themeBatch;
    private WidgetPart _themeGrid;
    private WidgetFrameState _themeUpdate;
    private readonly GuiTheme _initialTheme = GuiTheme.Default;
    private WindowTheme? LayoutTheme => _themeBatch is null ? Theme : WidgetPaint.FindTheme(null, _themeBatch);
    private readonly Dictionary<int, SlotPaint> _themeSlots = [];

    private struct SlotPaint
    {
        internal WidgetPart Part, Amount;
        internal int Count;
        internal string? CountText;
        internal float Seconds;
        internal string? SecondsText;
    }

    /// <summary>The text style for the cooldown countdown, defaulting to slot.count.</summary>
    public string? CooldownTextStyleName { get; set; }

    /// <summary>Optionally chooses a canvas style for each cell.</summary>
    public Func<int, string?>? CellStyle { get; set; }

    private string SlotStyle => StyleName ?? "slot";
    private string GroundStyle => GroundStyleName ?? "slots";

    internal (float Width, float Height, float Gap) LayoutCells()
    {
        if (!WidgetMetrics.TryGet(LayoutTheme, SlotStyle, out var cell)) return (SlotWidth, SlotHeight, Spacing);
        WidgetMetrics.TryGet(LayoutTheme, GroundStyle, out var grid);
        return (_setSlotWidth ?? (cell.Minimum.X > 0 ? cell.Minimum.X : SlotWidth),
            _setSlotHeight ?? (cell.Minimum.Y > 0 ? cell.Minimum.Y : SlotHeight), _setSpacing ?? grid.Gap);
    }

    private void DrawThemed(SpriteBatch batch, WidgetPaint paint)
    {
        Rect? clip = VisibleBounds;
        if (clip is { } viewport) paint.BeginRegion(viewport);
        try
        {
            paint.Box(ContentBounds, GroundStyle, StyleState.Rest, ref _themeGrid, opacity: Opacity);
            foreach (SlotGridCandidate candidate in VisibleSlotCandidates())
                DrawThemedSlot(batch, paint, candidate);
        }
        catch
        {
            if (clip.HasValue) paint.AbandonRegion();
            throw;
        }
        if (clip.HasValue) paint.EndRegion();
    }

    private void DrawThemedSlot(SpriteBatch batch, WidgetPaint paint, SlotGridCandidate candidate)
    {
        int index = candidate.Index;
        Rect bounds = candidate.SlotRect;
        bool occupied = _content.TryGetValue(index, out SlotContent content);
        bool current = paint.Current(_themeUpdate);
        bool drop = current && index == DropTargetSlot;
        string style = drop ? DropStyleName ?? "slot.drop" :
            CellStyle?.Invoke(index) ?? (occupied ? SlotStyle : EmptyStyleName ?? "slot.empty");
        StyleState state = WidgetPaint.State(drop ? DropTargetAccepted : !content.Disabled, current && index == PressedSlot,
            hovered: current && index == HoveredSlot || drop);
        _themeSlots.TryGetValue(index, out SlotPaint drawn);
        var box = paint.Begin(bounds, style, state, ref drawn.Part, opacity: Opacity, padX: IconInset, padY: IconInset);
        Rect icon = IconInset == 4 ? box.Content : Inset(box.Bounds, IconInset);
        if (occupied) DrawThemedContent(paint, box, icon, content);
        if (DrawSlotContent is { } draw)
        {
            draw(index, bounds, batch);
            paint.ResumeAfterSprites();
        }
        paint.End(box);
        if (KeybindLabels is { } keys && index < keys.Length && keys[index] is { Length: > 0 } keyText)
        {
            Rect key = Inset(bounds, KeybindLabelPad);
            paint.Label(box, key, KeyStyleName ?? "slot.key", keyText, ThemeTextAnchor.TopLeft,
                KeybindLabelScale, KeybindLabelColor == _initialTheme.TextMuted ? null : (Color)KeybindLabelColor);
        }
        if (occupied)
        {
            if (drawn.Count != content.Count)
            {
                drawn.Count = content.Count;
                drawn.CountText = content.Count > 0 ? content.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
            }
            string? count = CountFormatter is null ? drawn.CountText : CountFormatter(index, content);
            if (!string.IsNullOrEmpty(count)) DrawThemedCount(paint, box, count, content.Count, ref drawn.Amount);
            float seconds = MathF.Ceiling(content.CooldownSeconds);
            if (float.IsFinite(seconds) && seconds > 0)
                paint.Label(box, icon, CooldownTextStyleName ?? "slot.count",
                    ResolveSeconds(seconds, ref drawn), ThemeTextAnchor.Centre, 1);
        }
        _themeSlots[index] = drawn;
    }

    private void DrawThemedContent(WidgetPaint paint, WidgetBox box, Rect icon, in SlotContent content)
    {
        if (TryResolveIcon(content, out Texture2D texture, out Vector4 uv))
        {
            Vector4 tint = content.Disabled ? DimRgb(content.Tint, DisabledIconDim) : content.Tint;
            paint.ContentPicture(box, icon, texture, uv, (Color)tint);
        }
        else if (content.IconId is { } name)
            paint.Icon(box, name, icon, content.Tint);

        if (content.Cooldown > 0)
            paint.Cooldown(icon, content.Cooldown, WidgetPaint.CallerColor(CooldownTint, GuiSurface.DefaultCooldownTint),
                CooldownStyleName ?? "slot.cooldown", Opacity);
    }

    private void DrawThemedCount(WidgetPaint paint, WidgetBox box, string count, int quantity, ref WidgetPart amount)
    {
        Rect bounds = Inset(box.Bounds, CountPad);
        string textStyle = CountStyleName ?? "slot.count";
        Vector2 size = paint.TextSize(textStyle, count);
        float minimumScale = 0;
        if (AmountStyleName is { Length: > 0 } style)
        {
            WidgetMetrics metrics = paint.Metrics(style);
            float wanted = size.X * CountScale;
            if (quantity < 100_000 && wanted + metrics.Horizontal > bounds.Width)
            {
                float unit = paint.HorizontalUnit;
                bounds = Inset(box.Bounds, MathF.Min(CountPad, unit));
                Rect innerPad = WidgetMetrics.FitSides(bounds, metrics.Content(bounds), wanted, unit);
                metrics = metrics with { Pad = metrics.Pad with { X = innerPad.X - bounds.X, Z = bounds.Right - innerPad.Right } };
                minimumScale = BadgeMinimum(CountScale, paint.TextUnits(textStyle));
            }
            float width = MathF.Min(bounds.Width, MathF.Max(metrics.Minimum.X, wanted + metrics.Horizontal));
            float height = MathF.Min(bounds.Height, MathF.Max(metrics.Minimum.Y, size.Y * CountScale + metrics.Vertical));
            Rect badge = new(bounds.Right - width, bounds.Bottom - height, width, height);
            paint.Box(badge, style, StyleState.Rest, ref amount, opacity: Opacity);
            Rect inner = metrics.Content(badge);
            if (inner.Width > 0 && inner.Height > 0) bounds = inner;
        }
        float scale = MathF.Max(minimumScale, MathF.Min(CountScale, bounds.Width / size.X));
        paint.Label(box, bounds, textStyle, count, ThemeTextAnchor.BottomRight, scale,
            CountColor == _initialTheme.Text ? null : (Color)CountColor);
    }

    internal static float BadgeMinimum(float requestedScale, float textUnits) =>
        MathF.Min(requestedScale, 13 / textUnits);

    private static string ResolveSeconds(float seconds, ref SlotPaint drawn)
    {
        seconds = MathF.Ceiling(seconds);
        if (drawn.Seconds != seconds || drawn.SecondsText is null)
        {
            drawn.Seconds = seconds;
            drawn.SecondsText = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        return drawn.SecondsText;
    }

    private static Rect Inset(Rect bounds, float pad) =>
        new(bounds.X + pad, bounds.Y + pad, MathF.Max(0, bounds.Width - 2 * pad), MathF.Max(0, bounds.Height - 2 * pad));
}
