using System;
using System.Numerics;
using KhaozEngine.App;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;

namespace KhaozEngine.Gui;

public static partial class PanelFrame
{
    private static void DrawThemedTitle(WidgetPaint paint, Rect row, Rect close, float padding,
        LocalizedText title, LocalizedText readout, bool showClose, bool closeHovered)
    {
        WidgetPart part = default;
        var band = paint.Begin(row, "window.title", StyleState.Rest, ref part, padX: padding);
        float right = showClose ? close.X - padding : band.Content.Right;
        Rect text = band.Content with { Width = MathF.Max(0, right - band.Content.X) };
        string detail = readout.Resolve();
        if (detail.Length != 0)
        {
            float width = MathF.Min(text.Width / 2, paint.TextWidth("text.quiet", detail));
            paint.Text(new(text.Right - width, text.Y, width, text.Height), "text.quiet", detail, ThemeTextAnchor.Right);
            text = text with { Width = MathF.Max(0, text.Width - width - padding) };
        }
        paint.Text(text, "text.title", title.Resolve(), ThemeTextAnchor.Centre);
        if (showClose) DrawThemedClose(paint, close, closeHovered);
        paint.End(band);
    }

    private static void DrawThemedClose(WidgetPaint paint, Rect bounds, bool hovered)
    {
        WidgetPart part = default;
        var box = paint.Begin(bounds, "window.close", WidgetPaint.State(hovered: hovered), ref part);
        if (!paint.Icon(box, "close", box.Content))
        {
            float inset = MathF.Min(bounds.Width, bounds.Height) * CrossInsetShare;
            paint.Cross(bounds, inset, paint.Ink(box));
        }
        paint.End(box);
    }
}
