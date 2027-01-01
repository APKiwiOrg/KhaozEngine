using System;
using System.Numerics;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;

namespace KhaozEngine.Gui;

public sealed partial class DraggableBottomSheet
{
    /// <summary>The sheet style name in the canvas theme, defaulting to sheet.</summary>
    public string? StyleName { get; set; }

    /// <summary>The handle style name in the canvas theme, defaulting to sheet.handle.</summary>
    public string? HandleStyleName { get; set; }

    /// <summary>The window theme used to lay out the sheet before its first draw.</summary>
    public WindowTheme? Theme { get; set; }

    private WidgetPart _themeSheet, _themeHandle;
    private SpriteBatch? _themeBatch;
    private Rect InnerBounds => WidgetMetrics.TryGet(_themeBatch is null ? Theme : WidgetPaint.FindTheme(null, _themeBatch), StyleName ?? "sheet", out var theme)
        ? theme.Content(Bounds) : Bounds;

    private void DrawThemed(WidgetPaint paint, Action<Rect, float> drawContent)
    {
        paint.BeginWindow(Bounds);
        try { PaintSheet(paint, drawContent); }
        catch { paint.AbandonWindow(); throw; }
        paint.EndWindow();
    }

    private void PaintSheet(WidgetPaint paint, Action<Rect, float> drawContent)
    {
        var sheet = paint.Begin(Bounds, StyleName ?? "sheet", StyleState.Rest, ref _themeSheet, window: true);
        string style = HandleStyleName ?? "sheet.handle";
        Vector2 size = paint.IntrinsicSize(style);
        Rect handle = HandleBounds;
        float width = MathF.Min(size.X > 0 ? size.X : 40, handle.Width);
        float height = MathF.Min(size.Y > 0 ? size.Y : 4, handle.Height);
        paint.Box(new(handle.X + (handle.Width - width) / 2, handle.Y + (handle.Height - height) / 2, width, height),
            style, WidgetPaint.State(pressed: _motion.IsDragging && (_handle || _nativeHandle)), ref _themeHandle);
        paint.BeginRegion(ContentBounds);
        drawContent(ContentBounds, ScrollOffset);
        paint.EndRegion();
        paint.End(sheet);
    }
}
