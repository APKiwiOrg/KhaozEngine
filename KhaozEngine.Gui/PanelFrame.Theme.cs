using System;
using System.Numerics;
using KhaozEngine.App;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;

namespace KhaozEngine.Gui;

public static partial class PanelFrame
{
    private static void DrawThemedTitle(WidgetPaint paint, Rect row, Rect close, float padding,
        LocalizedText title, LocalizedText readout, bool showClose, bool closeHovered, GuiAlign align)
    {
        WidgetPart part = default;
        var band = paint.Begin(row, "window.title", StyleState.Rest, ref part, padX: padding);
        float gap = paint.Gap("window.title");
        float right = showClose ? MathF.Min(band.Content.Right, close.X - gap) : band.Content.Right;
        Rect text = band.Content with { Width = MathF.Max(0, right - band.Content.X) };
        string detail = readout.Resolve();
        if (detail.Length != 0)
        {
            float width = MathF.Min(text.Width / 2, paint.TextWidth("text.quiet", detail));
            paint.Text(new(text.Right - width, text.Y, width, text.Height), "text.quiet", detail, ThemeTextAnchor.Right);
            text = text with { Width = MathF.Max(0, text.Width - width - gap) };
        }
        paint.Text(text, "text.title", title.Resolve(), WidgetPaint.Anchor(align));
        if (showClose) DrawThemedClose(paint, close, closeHovered);
        paint.End(band);
    }

    private static void DrawThemedClose(WidgetPaint paint, Rect bounds, bool hovered)
    {
        WidgetPart part = default;
        var box = paint.Begin(bounds, "window.close", WidgetPaint.State(hovered: hovered), ref part);
        float side = MathF.Min(paint.Height(18), MathF.Min(box.Content.Width, box.Content.Height));
        Rect icon = new(box.Content.X + (box.Content.Width - side) / 2, box.Content.Y + (box.Content.Height - side) / 2,
            side, side);
        if (!paint.Icon(box, "close", icon)) paint.CloseIcon(icon, paint.Ink(box));
        paint.End(box);
    }
}
