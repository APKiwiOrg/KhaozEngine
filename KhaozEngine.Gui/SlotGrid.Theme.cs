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

    private SpriteBatch? _themeBatch;
    private readonly Dictionary<int, SlotPaint> _themeSlots = [];

    private struct SlotPaint
    {
        internal WidgetPart Part;
        internal int Count;
        internal string? CountText;
    }

    private string SlotStyle => StyleName ?? "slot";

    internal (float Width, float Height, float Gap) LayoutCells()
    {
        if (!WidgetMetrics.TryGet(null, _themeBatch, SlotStyle, out var metrics)) return (SlotWidth, SlotHeight, Spacing);
        return (SlotWidth == 48 && metrics.Minimum.X > 0 ? metrics.Minimum.X : SlotWidth,
            SlotHeight == 48 && metrics.Minimum.Y > 0 ? metrics.Minimum.Y : SlotHeight,
            Spacing == 4 ? metrics.Gap : Spacing);
    }

    private void DrawThemed(SpriteBatch batch, WidgetPaint paint)
    {
        Rect? clip = VisibleBounds;
        if (clip is { } viewport) paint.BeginRegion(viewport);
        try
        {
            foreach (SlotGridCandidate candidate in VisibleSlotCandidates())
                DrawThemedSlot(batch, paint, candidate);
        }
        finally
        {
            if (clip.HasValue) paint.EndRegion();
        }
    }

    private void DrawThemedSlot(SpriteBatch batch, WidgetPaint paint, SlotGridCandidate candidate)
    {
        int index = candidate.Index;
        Rect bounds = candidate.SlotRect;
        bool occupied = _content.TryGetValue(index, out SlotContent content);
        bool drop = index == DropTargetSlot;
        string style = drop ? DropStyleName ?? "slot.drop" : occupied ? SlotStyle : EmptyStyleName ?? "slot.empty";
        StyleState state = WidgetPaint.State(drop ? DropTargetAccepted : !content.Disabled, index == PressedSlot,
            hovered: index == HoveredSlot || drop);
        _themeSlots.TryGetValue(index, out SlotPaint drawn);
        var box = paint.Begin(bounds, style, state, ref drawn.Part, opacity: Opacity, padX: IconInset, padY: IconInset);
        if (occupied)
        {
            if (drawn.Count != content.Count)
            {
                drawn.Count = content.Count;
                drawn.CountText = content.Count > 0 ? content.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
            }
            string? count = CountFormatter is null ? drawn.CountText : CountFormatter(index, content);
            DrawThemedContent(paint, box, content, count);
        }
        if (DrawSlotContent is { } draw)
        {
            draw(index, bounds, batch);
            paint.ResumeAfterSprites();
        }
        if (KeybindLabels is { } keys && index < keys.Length && keys[index] is { Length: > 0 } keyText)
        {
            Rect key = Inset(bounds, KeybindLabelPad);
            paint.StyledText(box, key, KeyStyleName ?? "slot.key", keyText, ThemeTextAnchor.TopLeft,
                KeybindLabelScale, KeybindLabelColor == GuiTheme.Default.TextMuted ? null : (Color)KeybindLabelColor);
        }
        paint.End(box);
        _themeSlots[index] = drawn;
    }

    private void DrawThemedContent(WidgetPaint paint, WidgetBox box, in SlotContent content, string? count)
    {
        Rect icon = IconInset == 4 ? box.Content : Inset(box.Bounds, IconInset);
        if (TryResolveIcon(content, out Texture2D texture, out Vector4 uv))
        {
            Vector4 tint = content.Disabled ? DimRgb(content.Tint, DisabledIconDim) : content.Tint;
            paint.Image(icon, texture, uv, GuiDraw.WithOpacity(tint, Opacity));
        }
        else if (content.IconId is { } name)
            paint.Icon(box, name, icon, content.Tint);

        if (content.Cooldown > 0)
            paint.Cooldown(icon, content.Cooldown, WidgetPaint.CallerColor(CooldownTint, GuiSurface.DefaultCooldownTint),
                CooldownStyleName ?? "slot.cooldown", Opacity);
        if (!string.IsNullOrEmpty(count))
            paint.StyledText(box, Inset(box.Bounds, CountPad), CountStyleName ?? "slot.count", count, ThemeTextAnchor.BottomRight,
                CountScale, CountColor == GuiTheme.Default.Text ? null : (Color)CountColor);
    }

    private static Rect Inset(Rect bounds, float pad) =>
        new(bounds.X + pad, bounds.Y + pad, MathF.Max(0, bounds.Width - 2 * pad), MathF.Max(0, bounds.Height - 2 * pad));
}
