using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.App;
using KhaozEngine.Gui;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;
using Xunit;

namespace KhaozEngine.Tests.Gui;

/// <summary>What the drawing code meets seldom: nested windows, pictures of one fitting side and words without room.</summary>
internal static class DetailRareCases
{
    private const string Family = "DetailRare";

    private static WidgetPaint Open(CanvasRecordScene s)
    {
        Assert.True(WidgetPaint.TryOpen(s.Batch, out var paint));
        return paint;
    }

    private static void Windows(CanvasRecordScene s) => s.At(330, () =>
    {
        WidgetPaint paint = Open(s);
        WidgetPart part = default;
        void Glow(float x, string style = "glow.part") => paint.Box(new(x, 30, 24, 16), style, StyleState.Rest, ref part);
        paint.BeginWindow(new(10, 10, 300, 100));
        Glow(20);
        Glow(50, "faint");
        paint.BeginWindow(new(80, 20, 100, 60));
        Glow(90);
        Glow(130, "faint");
        paint.EndWindow();
        Glow(200);
        paint.EndWindow();
        Glow(330);
        Glow(370, "faint");
    });

    private static void Pictures(CanvasRecordScene s) => s.At(330, () =>
    {
        WidgetPaint paint = Open(s);
        WidgetPart part = default;
        float x = 20;
        foreach (var (width, height) in new[] { (12f, 8f), (12, 20), (20, 8), (20, 20), (12, 0), (0, 8), (11, 8), (12, 7) })
        {
            paint.Box(new(x, 20, width, height), "badge.box", StyleState.Rest, ref part);
            x += 30;
        }
    });

    private static void Letters(CanvasRecordScene s)
    {
        var parts = new WidgetPart[2];
        foreach (var (time, state) in new[] { (0, StyleState.Rest), (20, StyleState.Hover), (50, StyleState.Hover), (80, StyleState.Hover), (120, StyleState.Pressed), (180, StyleState.Pressed), (240, StyleState.Pressed), (300, StyleState.Pressed) })
            s.At(time, () =>
            {
                WidgetPaint paint = Open(s);
                var box = paint.Begin(new(20, 20, 90, 30), "letters", state, ref parts[0]);
                paint.Label(box, "Brass gears and bars", ref parts[0]);
                paint.End(box);
                paint.DirectLabel(new(20, 60, 90, 30), "letters", state, "Brass gears and bars", ThemeTextAnchor.Left);
            });
    }

    private static void Words(CanvasRecordScene s) => s.At(330, () =>
    {
        WidgetPaint paint = Open(s);
        WidgetPart part = default;
        var box = paint.Begin(new(20, 20, 90, 30), "odd", StyleState.Rest, ref part);
        foreach (Rect bounds in (Rect[])[new(20, 60, 0, 30), new(20, 60, 30, 0), new(20, 60, -1, 30), new(20, 60, .5f, 30), new(20, 60, 1.5f, 30), new(20, 60, 30, .5f)])
            paint.Label(box, bounds, "plain.line", "Iron", ThemeTextAnchor.Left, 1);
        foreach (float scale in (float[])[float.NaN, float.PositiveInfinity, 0, -1, .01f])
            paint.Label(box, new(20, 90, 90, 30), "plain.line", "Iron", ThemeTextAnchor.Left, scale);
        paint.Label(box, new(20, 120, 90, 30), "plain.line", "", ThemeTextAnchor.Left, 1);
        paint.End(box);
    });

    private static void Answers(CanvasRecordScene s)
    {
        void Draw() => s.At(330, () =>
        {
            float x = 20;
            foreach (WidgetState state in Enum.GetValues<WidgetState>())
            {
                Rect box = new(x, 20, 40, 30);
                s.Note("drawn", string.Join(',', ThemeDraw.Box(s.Batch, box, "odd", state, focused: state == WidgetState.Hover), ThemeDraw.Label(s.Batch, box with { Y = 60 }, "letters", state, LocalizedText.Raw("Iron")),
                    ThemeDraw.Picture(s.Batch, box with { Y = 100 }, "odd", state, s.Gear, new(0, 0, 1, 1), Color.White)));
                x += 50;
            }
            s.Note("drawn", string.Join(',', ThemeDraw.Text(s.Batch, new(20, 140, 60, 20), "deep.line", LocalizedText.Raw("Iron bars\nand gears")), ThemeDraw.Icon(s.Batch, new(100, 140, 70, 20), "tail"), ThemeDraw.Icon(s.Batch, new(180, 140, 20, 70), "again", GuiAlign.Right), ThemeDraw.Icon(s.Batch, new(260, 140, 70, 20), "nothing")));
            foreach (string key in (string[])["E", "Tab ", "Space\nbar", ""]) s.Note("key", ThemeDraw.Key(s.Batch, new(20 + 60 * key.Length, 220), LocalizedText.Raw(key)));
        });
        Draw();
    }

    private static void Resized(CanvasRecordScene s)
    {
        void Draw()
        {
            float x = 20;
            foreach (string style in (string[])["paint", "badge.box", "long.box", "glow.part"])
            {
                ThemeDraw.Box(s.Batch, new(x, 20, 60, 40), style);
                x += 80;
            }
        }
        foreach (float size in (float[])[1.5f, .75f, 1])
        {
            s.Theme.PlayerSize = size;
            s.At(330, Draw);
            s.Resize(size, 330);
            s.At(330, Draw);
        }
    }

    private static void Tight(CanvasRecordScene s) => s.At(330, () =>
    {
        WidgetPaint paint = Open(s);
        WidgetPart part = default, fill = default, knob = default;
        int at = 0;
        foreach (StyleState state in (StyleState[])[StyleState.Rest, StyleState.Hover])
        foreach (string style in (string[])["letters", "bare"])
        {
            float words = paint.Font(null, style, state: state).Measure("Forge of iron").X;
            foreach (float less in (float[])[-1, 0, .01f, .015f, .02f, 1])
            foreach (string? icon in (string?[])[null, "mark"])
                paint.Button(new(20 + 130 * (at % 6), 20 + 30 * (at++ / 6), words - less, 24), style, "Forge of iron", state, 1, 1, ref part, icon: icon);
        }
        paint.Button(new(20, 300, 40, .5f), "bare", "Forge", StyleState.Rest, 1, 1, ref part, icon: "mark");
        at = 0;
        foreach (float value in (float[])[-.5f, 0, .5f, 1, 1.5f])
        foreach (float opacity in (float[])[float.NaN, -1, .5f, 2])
        {
            Rect track = new(20 + 90 * (at % 8), 340 + 30 * (at++ / 8), 80, 12);
            paint.Slider(track, track with { X = track.X + 20, Y = track.Y - 4, Width = 9, Height = 20 }, value, true, false, at % 2 == 0, true, opacity, ref part, ref fill, ref knob);
        }
    });

    private static void Lines(CanvasRecordScene s) => s.At(330, () =>
    {
        WidgetPaint paint = Open(s);
        WidgetPart part = default, other = default;
        const string words = "Iron bars\nand brass gears for the gate";
        foreach (StyleState state in (StyleState[])[StyleState.Rest, StyleState.Hover, StyleState.Selected])
        {
            var box = paint.Begin(new(20, 20, 90, 60), "odd", state, ref part);
            s.Note("hint", RecordBits.Four(paint.HintInk(box)));
            paint.Label(box, new(20, 20, 90, 60), "plain.line", words, ThemeTextAnchor.Left, 1);
            paint.Label(box, new(120, 20, 90, 60), "plain.line", words, ref other, ThemeTextAnchor.Left);
            paint.Label(box, new(220, 20, 90, 60), "plain.line", words, ref other, ThemeTextAnchor.Left, wrap: true);
            paint.Text(new(320, 20, 90, 60), "wrap.line", words, ThemeTextAnchor.Left);
            paint.End(box);
        }
        s.Note("size", RecordBits.Float(paint.TextSize("plain.line", words).X) + "," + RecordBits.Float(paint.TextSize("wrap.line", words).Y));
    });

    internal static IEnumerable<DetailCase> All =>
    [
        new(Family, "what the direct calls answer", Answers), new(Family, "pictures in the frame in which the size changes", Resized), new(Family, "buttons that just fit and sliders beyond their ends", Tight), new(Family, "words on one line and on many", Lines),
        new(Family, "a window in a window and lights that do not shine", Windows), new(Family, "pictures of which one side fits", Pictures), new(Family, "pictures of which one side fits in a larger window", Pictures, 1),
        new(Family, "letters that change half way", Letters), new(Family, "words without room or scale", Words),
    ];
}
