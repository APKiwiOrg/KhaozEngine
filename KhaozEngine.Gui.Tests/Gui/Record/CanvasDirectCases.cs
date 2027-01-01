using System.Numerics;
using KhaozEngine.Gui;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;
using KhaozEngine.Windowing;

namespace KhaozEngine.Tests.Gui;

internal static partial class CanvasWidgetCases
{
    internal static void GuiSurface(CanvasRecordScene s)
    {
        var c = s.Case;
        var gui = new GuiSurface(s.White) { ButtonStyleName = Style, IconButtonStyleName = Style };
        if (c.Expanded)
        {
            gui.IconAtlas = new IconAtlas();
            gui.IconAtlas.Register("gear", s.White, Full);
        }
        var pointer = new Pointer();
        s.Draw(() =>
        {
            gui.Begin(s.Batch, pointer);
            gui.Panel(c.Box, new Vector4(.125f, .25f, .5f, c.Opacity), Vector4.One, 2);
            gui.Image(c.Box with { X = c.Box.Right + 2 }, s.White, Full, Vector4.One);
            gui.Swatch(c.Box with { Width = 16, Height = 16 }, new Vector4(.25f, .75f, .5f, 1));
            gui.Label(s.Font, c.Box, c.Text, Vector4.One);
            gui.Button(s.Font, c.Box with { Y = c.Box.Bottom + 8 }, c.Text, GuiStyle.Default, c.Enabled, c.Selected, c.TextScale);
            gui.IconButton(new(140, 124, 54, 42), "mark", GuiStyle.Default, c.Enabled, c.Selected);
            gui.StatChip(new(200, 124, 166, 42), c.Expanded ? "gear" : "mark", c.Text, Text("42"), s.Font, GuiStyle.Default);
            if (c.Expanded)
            {
                gui.Icon(new(25, 170, 30, 32), "gear", Vector4.One);
                gui.Label(s.Font, Text("Point label"), new Vector2(60, 170), Vector4.One);
                gui.Slider(new(27, 214, 140, 26), .375f);
                gui.CooldownOverlay(new(171, 209, 43, 38), .375f);
            }
        }, p => pointer = p);
    }

    internal static void ThemeDrawBox(CanvasRecordScene s)
    {
        var c = s.Case;
        s.Draw(() =>
        {
            string style = c.Expanded ? c.Content == 4 ? "record.swap" : "record.mix" : Style;
            if (c.Turn == 0)
                ThemeDraw.Box(s.Batch, c.Box, style, c.State, c.Focus, c.Opacity);
            else
                ThemeDraw.Box(s.Batch, c.Box, style, new WidgetBlend(
                    c.Turn > 0 ? WidgetState.Rest : WidgetState.Hover,
                    c.Turn > 0 ? WidgetState.Hover : WidgetState.Rest, 1f / 3), c.Focus, c.Opacity);
            if (c.Expanded && c.Turn < 0)
                ThemeDraw.Box(s.Batch, c.Box, "record.swap", new WidgetBlend(WidgetState.Rest, WidgetState.Hover, 1));
        });
    }

    internal static void ThemeDrawText(CanvasRecordScene s) =>
        s.Draw(() => ThemeDraw.Text(s.Batch, s.Case.Box, s.Case.Icon ? "text.probe" : "text",
            s.Case.Text, s.Case.Selected ? GuiAlign.Right : GuiAlign.Center,
            s.Case.Content == 3 ? new Color(.35f, .55f, .9f, .5f) : null));

    internal static void ThemeDrawLabel(CanvasRecordScene s) =>
        s.Draw(() => ThemeDraw.Label(s.Batch, s.Case.Box, Style, s.Case.State, s.Case.Text,
            s.Case.Selected ? GuiAlign.Right : GuiAlign.Left));

    internal static void ThemeDrawKey(CanvasRecordScene s) =>
        s.Draw(() => ThemeDraw.Key(s.Batch, new(21.5f, 23.25f), s.Case.Text));

    internal static void ThemeDrawIcon(CanvasRecordScene s) =>
        s.Draw(() => ThemeDraw.Icon(s.Batch, s.Case.Box, s.Case.Content == 2 ? "missing" : "mark",
            s.Case.Selected ? GuiAlign.Right : GuiAlign.Left, s.Case.Content == 3 ? Color.White : null));

    internal static void ThemeDrawPicture(CanvasRecordScene s)
    {
        var c = s.Case;
        s.Draw(() =>
        {
            if (c.Icon)
                ThemeDraw.Picture(s.Batch, c.Box, Style, c.State, s.White, new(.25f, -0f, .5f, 1),
                    new Color(.4f, .65f, .7f, c.Opacity), new Rect(45, 55, 30, 20));
            else
                ThemeDraw.Picture(s.Batch, c.Box, Style, c.State, s.White, Full, Color.White);
        });
    }
}
