using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.App;
using KhaozEngine.Gui;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;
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
        foreach (var (width, height) in new[] { (6f, 4f), (6, 20), (20, 4), (20, 20), (6, 0), (0, 4), (5, 4), (6, 3) })
        {
            paint.Box(new(x, 20, width, height), "badge.box", StyleState.Rest, ref part);
            x += 30;
        }
    });

    private static void Letters(CanvasRecordScene s)
    {
        var parts = new WidgetPart[2];
        foreach (var (time, state) in new[] { (0, StyleState.Rest), (20, StyleState.Hover), (50, StyleState.Hover), (60, StyleState.Rest), (70, StyleState.Rest), (85, StyleState.Hover), (110, StyleState.Hover), (120, StyleState.Pressed), (180, StyleState.Pressed), (240, StyleState.Pressed), (300, StyleState.Pressed) })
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
            foreach (string style in (string[])["paint", "badge.box", "long.box", "glow.part", "thin.box"])
            {
                ThemeDraw.Box(s.Batch, new(x, 20, 60, 40), style);
                x += 80;
            }
        }
        foreach (float size in (float[])[1.5f, .25f, .75f, 1])
        {
            s.Theme.PlayerSize = size;
            s.At(330, Draw);
            s.Resize(size, 330);
            s.At(330, Draw);
        }
    }

    private static void Comes(CanvasRecordScene s)
    {
        var parts = new WidgetPart[3];
        StyleState[] states = [StyleState.Rest, StyleState.Hover, StyleState.Hover, StyleState.Rest, StyleState.Rest, StyleState.Hover, StyleState.Hover, StyleState.Selected, StyleState.Selected, StyleState.Selected, StyleState.Rest, StyleState.Rest, StyleState.Rest];
        for (int i = 0; i < states.Length; i++)
            s.At(i * 30, () =>
            {
                WidgetPaint paint = Open(s);
                paint.Box(new(20, 20, 50, 30), "come.go", states[i], ref parts[0], opacity: .7f);
                paint.Box(new(90, 20, 50, 30), "come.go", states[i], ref parts[1], opacity: .7f, fill: new Vector4(.9f, .2f, .1f, .8f));
                var box = paint.Begin(new(160, 20, 50, 30), "come.go", states[i], ref parts[2]);
                paint.ContentPicture(box, new(165, 25, 24, 16), s.Gear, new(0, 0, 1, 1), Color.White);
                paint.Icon(box, "tail", new(190, 25, 16, 16));
                paint.End(box);
            });
    }

    private static void Long(CanvasRecordScene s) => s.At(330, () =>
    {
        foreach (float width in (float[])[90, 4096, 5000, 8192]) ThemeDraw.Box(s.Batch, new(20, 20 + width / 50, width, width == 8192 ? 2 : 12), "long.box");
    });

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

    private static void Dialogs(CanvasRecordScene s)
    {
        PopupRow[] rows = [PopupRow.Header(LocalizedText.Raw("Trade")), PopupRow.Stat(LocalizedText.Raw("A line without a value that runs on over the width"), default, Vector4.One), PopupRow.Spacer(), PopupRow.Stat(LocalizedText.Raw("Iron"), LocalizedText.Raw("14"), Vector4.One)];
        foreach (var (body, title, share) in new[] { (s.Font, null, .7f), (null, s.Font, .7f), (s.Font, s.Font, .7f), (s.Font, s.Font, .01f) })
        {
            var panel = new PopupPanel { Viewport = new(460, 330), BodyFont = body!, TitleFont = title!, TitleContent = LocalizedText.Raw("Market"), WrapLongLabels = true, WidthFraction = share };
            panel.SetRows(rows);
            s.Note("before", panel.PanelRect());
            s.Note("before", panel.ContentRect());
            s.At(0, () => panel.Draw(s.Batch, s.White, new DetailHand(s).Pointer));
            s.Note("after", panel.PanelRect());
            s.Note("after", panel.ContentRect());
        }
    }

    private static void Menus(CanvasRecordScene s)
    {
        SpriteFont large = SpriteFont.Build(s.Batch.Device, DefaultFont.Bytes, 23);
        ContextMenuEntry[] entries = [ContextMenuEntry.Of(LocalizedText.Raw("Open"), LocalizedText.Raw("12")), ContextMenuEntry.Of(LocalizedText.Raw("Lock the gate"))];
        foreach (var (title, body) in new[] { (large, s.Font), (s.Font, large) })
        {
            var menu = new ContextMenu(title, body) { Viewport = new(700, 500) };
            menu.Open(LocalizedText.Raw("Gate"), entries, new(60, 70));
            s.Note("menu", menu.Bounds);
            s.Note("entry", menu.EntryBounds(1));
            s.At(0, () => menu.Draw(s.Batch, s.White));
            s.Note("menu", menu.Bounds);
        }
    }

    private static void Settings(CanvasRecordScene s)
    {
        DraggableBottomSheet[] sheets = [.. ((string[])["slot.wide", "slot.high"]).Select(handle => new DraggableBottomSheet([BottomSheetDetent.Fixed("low", 90)], "low") { StyleName = "odd", HandleStyleName = handle })];
        ScrollablePanel[] lists =
        [
            new(new(20, 300, 120, 110)) { Theme = s.Theme, ItemCount = 500, ScrollbarStyleName = "bare" }, new(new(160, 300, 120, 110)) { Theme = s.Theme, ItemCount = 12, ScrollbarStyleName = null }, new(new(300, 300, 120, 110)) { Theme = s.Theme, ItemCount = 12 },
        ];
        var bar = new ProgressBar(new(20, 420, 120, 20), .9f);
        var number = new NumberField(new(160, 420, 90, 34), 12);
        var hand = new DetailHand(s);
        void Draw()
        {
            for (int i = 0; i < sheets.Length; i++)
            {
                sheets[i].Update(hand.Input, new Rect(20 + 260 * i, 20, 240, 260), default, 300, .03f);
                sheets[i].Draw(s.Batch, (box, _) => ThemeDraw.Box(s.Batch, box with { Height = 30 }, "bare"));
            }
            foreach (ScrollablePanel list in lists)
            {
                list.DrawBackground(s.Batch, s.White);
                list.BeginClip(s.Batch);
                list.EndClip(s.Batch);
            }
            bar.Draw(s.Batch, s.White, s.Font);
            number.Update(hand.Input, .2f);
            number.Draw(s.Batch, s.White, s.Font);
            PanelFrame.DrawClose(s.Batch, s.White, new(300, 420, 20, 20), false);
        }
        Vector2 inside = new(200, 436);
        foreach (var (time, step) in ((double, Action)[])
            [(0, () => hand.Move(inside)), (20, () => hand.Press(inside)), (40, () => hand.Release(inside)), (60, () => bar.Fraction = .4f), (80, () => { }), (100, () => { }), (120, () => { }), (140, () => { }), (160, () => { }), (180, () => { })])
            s.At(time, () => { step(); Draw(); });
        foreach (float unit in (float[])[1.5f, .75f]) s.Through(new SkewedViewport(1.25f, 1.25f, 4, 6), 200, Draw, unit);
    }

    private static void Ends(CanvasRecordScene s) => s.At(330, () =>
    {
        int at = 0;
        foreach (string style in (string[])["paint", "one.cut", "last.place", "ring"])
        foreach (float share in (float[])[0, .25f, 1, 2])
        {
            ThemeDraw.Box(s.Batch, new(20 + 60 * (at % 8), 20 + 50 * (at / 8), 41, 33), style, new WidgetBlend(WidgetState.Rest, WidgetState.Hover, share), false, .6f);
            at++;
        }
    });

    private static void StillFocus(CanvasRecordScene s)
    {
        var parts = new WidgetPart[2];
        foreach (double time in (double[])[0, 330, 610])
            s.At(time, () =>
            {
                WidgetPaint paint = Open(s);
                int at = 0;
                foreach (string style in (string[])["slider", "menu.row"])
                {
                    var box = paint.Begin(new(20, 20 + 50 * at, 90, 30), style, StyleState.Rest, ref parts[at]);
                    paint.End(box);
                    paint.FocusOverlay(box);
                    at++;
                }
            });
    }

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
        new(Family, "what the direct calls answer", Answers), new(Family, "pictures in the frame in which the size changes", Resized), new(Family, "buttons that just fit and sliders beyond their ends", Tight), new(Family, "sliders with a focus light held still", Tight, Steady: true), new(Family, "pictures, borders and contents that come and go", Comes), new(Family, "a picture too wide for a page", Long, 2), new(Family, "words on one line and on many", Lines), new(Family, "changes that the caller leads to their end", Ends), new(Family, "menus with two fonts", Menus), new(Family, "widgets with settings that are seldom used", Settings), new(Family, "dialogs before and after their first frame", Dialogs),
        new(Family, "a window in a window and lights that do not shine", Windows), new(Family, "pictures of which one side fits", Pictures), new(Family, "pictures of which one side fits in a larger window", Pictures, 1),
        new(Family, "letters that change half way", Letters), new(Family, "a focus light over a box", StillFocus), new(Family, "a focus light over a box held still", StillFocus, Steady: true), new(Family, "words without room or scale", Words),
    ];
}
