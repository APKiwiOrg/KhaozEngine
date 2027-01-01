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

    private WidgetPart _themeSheet, _themeHandle;
    private SpriteBatch? _themeBatch;
    private Rect InnerBounds => WidgetMetrics.TryGet(null, _themeBatch, StyleName ?? "sheet", out var theme)
        ? theme.Content(Bounds) : Bounds;

    private void DrawThemed(WidgetPaint paint, Action<Rect, float> drawContent)
    {
        paint.BeginWindow(InnerBounds);
        var sheet = paint.Begin(Bounds, StyleName ?? "sheet", StyleState.Rest, ref _themeSheet, window: true);
        string style = HandleStyleName ?? "sheet.handle";
        Vector2 size = paint.IntrinsicSize(style);
        Rect handle = HandleBounds;
        float width = MathF.Min(size.X > 0 ? size.X : 40, handle.Width);
        float height = MathF.Min(size.Y > 0 ? size.Y : 4, handle.Height);
        paint.Box(new(handle.X + (handle.Width - width) / 2, handle.Y + (handle.Height - height) / 2, width, height),
            style, WidgetPaint.State(pressed: _motion.IsDragging && (_handle || _nativeHandle)), ref _themeHandle);
        paint.BeginRegion(ContentBounds);
        try { drawContent(ContentBounds, ScrollOffset); }
        finally
        {
            paint.EndRegion();
            paint.End(sheet);
            paint.EndWindow();
        }
    }
}
