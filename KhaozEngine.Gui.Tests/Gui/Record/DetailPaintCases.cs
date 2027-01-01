using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.App;
using KhaozEngine.Gui;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;

namespace KhaozEngine.Tests.Gui;

/// <summary>Layers of a box, mixed between each pair of states.</summary>
internal static class DetailPaintCases
{
    private const string Family = "DetailPaint";
    private static readonly Rect Box = new(61.25f, 47.5f, 83, 58);
    private static readonly float[] Shares = [.3f, .5f, .8f, .1f, .65f];

    private static readonly Vector4 Red = new(.9f, .2f, .1f, .8f);

    private static void CallerColors(CanvasRecordScene s)
    {
        foreach (string style in (string[])["paint", "ring", "faint", "odd"])
        {
            WidgetPart part = default, plain = default;
            foreach (var (time, state) in ((double, StyleState)[])[(0, StyleState.Rest), (20, StyleState.Hover), (40, StyleState.Hover), (60, StyleState.Rest), (80, StyleState.Selected), (110, StyleState.Selected), (130, StyleState.Disabled), (150, StyleState.Disabled), (400, StyleState.Pressed)])
                s.At(time, () =>
                {
                    Xunit.Assert.True(WidgetPaint.TryOpen(s.Batch, out var paint));
                    var box = paint.Begin(Box, style, state, ref part, focus: true, opacity: .9f, fill: Red);
                    paint.End(paint.Border(box, new Vector4(.1f, .3f, .9f, .7f), 2));
                    var bare = paint.Begin(Box with { Y = 150 }, style, state, ref plain, fill: new Vector4(.2f, .8f, .3f, .5f));
                    paint.End(bare);
                    paint.FocusOverlay(bare);
                });
        }
    }

    private static void Contents(CanvasRecordScene s)
    {
        WidgetPart part = default, words = default;
        foreach (var (time, state) in ((double, StyleState)[])[(0, StyleState.Rest), (20, StyleState.Hover), (45, StyleState.Hover), (60, StyleState.Rest), (75, StyleState.Pressed), (90, StyleState.Selected), (150, StyleState.Selected), (160, StyleState.Disabled), (185, StyleState.Disabled), (190, StyleState.Rest), (195, StyleState.Rest)])
            s.At(time, () =>
            {
                Xunit.Assert.True(WidgetPaint.TryOpen(s.Batch, out var paint));
                var box = paint.Begin(Box, "paint", state, ref part, opacity: .9f);
                paint.ContentPicture(box, new(70, 50, 20, 14), s.Gear, new(.125f, .25f, .5f, .375f), new Color(.9f, .7f, .5f, .8f));
                paint.Icon(box, "mark", new(95, 50, 20, 14));
                paint.Icon(box, "mark", new(95, 70, 20, 14), tint: Red);
                paint.Label(box, "Brass gear 17", ref part, ThemeTextAnchor.BottomRight);
                paint.Label(box, new(10, 130, 90, 30), "deep.line", "Ag", ref words, ThemeTextAnchor.Top);
                paint.Label(box, new(110, 130, 90, 30), "text.label", "Ag", ThemeTextAnchor.Bottom, .8f);
                paint.Label(box, new(210, 130, 90, 30), "text.label", "Ag", ThemeTextAnchor.TopRight, 1, new Color(1, 0, 0, 1));
                s.Note("ink", RecordBits.Four(paint.Ink(box)) + "\t" + RecordBits.Four(paint.HintInk(box)));
                paint.End(box);
            });
    }

    private static void Mixes(CanvasRecordScene s)
    {
        s.At(470, () =>
        {
            float y = 20;
            foreach (string style in (string[])["mix.picture", "mix.cover", "mix.light", "mix.first", "pulse.pair"])
            {
                float x = 20;
                foreach (float share in (float[])[.3f, .7f])
                foreach (bool back in (bool[])[false, true])
                {
                    ThemeDraw.Box(s.Batch, new(x, y, 50, 30), style, back ? new WidgetBlend(WidgetState.Hover, WidgetState.Rest, share) : new WidgetBlend(WidgetState.Rest, WidgetState.Hover, share));
                    x += 70;
                }
                y += 50;
            }
            foreach (string style in (string[])["shrink.x", "shrink.y", "edge.over", "long.box"])
            {
                float x = 20;
                foreach (Rect size in (Rect[])[new(0, 0, 30, 30), new(0, 0, 21, 19), new(0, 0, 20, 30), new(0, 0, 30, 20), new(0, 0, 11, 30), new(0, 0, 30, 11)])
                    ThemeDraw.Box(s.Batch, size with { X = x += 40, Y = y }, style);
                y += 50;
            }
            ThemeDraw.Picture(s.Batch, Box with { Y = 500 }, "content.gone", WidgetState.Rest, s.Gear, new(0, 0, 1, 1), Color.White);
            ThemeDraw.Icon(s.Batch, Box with { Y = 560 }, "mark", GuiAlign.Left, new Color(1, 0, 0, 1));
            ThemeDraw.Icon(s.Batch, Box with { Y = 560 }, "mark", GuiAlign.Right, new Color(0, 0, 1, 1));
            ThemeDraw.Icon(s.Batch, Box with { Y = 560 }, "mark", GuiAlign.Right, new Color(1, 1, 1, 0));
            foreach (Rect room in (Rect[])[new(20, 620, 0, 30), new(20, 620, 30, 0), new(20, 620, -4, 30), new(20, 620, 30, -4), new(20, 620, 9, 30), new(20, 620, 30, 9)])
                ThemeDraw.Text(s.Batch, room, "plain.line", LocalizedText.Raw("Room"));
            foreach (Color ink in (Color[])[new(1, 0, 0, 1), new(0, 0, 1, 1), new(0, 1, 0, 1), new(1, 1, 1, 0)])
                ThemeDraw.Text(s.Batch, new(120, 620, 90, 30), "plain.line", LocalizedText.Raw("Ink"), color: ink);
            ThemeDraw.Text(s.Batch, new(220, 620, 90, 30), "plain.line", LocalizedText.Raw(""));
            ThemeDraw.Box(s.Batch, new(220, 660, 60, 40), "ring", WidgetState.Selected);
            s.Batch.SetScissor(new Rect(300, 600, 90, 90));
            ThemeDraw.Box(s.Batch, new(290, 620, 60, 40), "pulse.pair", new WidgetBlend(WidgetState.Rest, WidgetState.Hover, .4f));
            s.Batch.ClearScissor();
            Xunit.Assert.True(WidgetPaint.TryOpen(s.Batch, out var paint));
            paint.BeginWindow(new(400, 600, 200, 90));
            WidgetPart one = default, two = default, three = default;
            paint.Slider(new(410, 620, 90, 20), new(450, 615, 12, 30), .5f, true, false, false, true, .9f, ref one, ref two, ref three);
            paint.Box(new(410, 650, 50, 30), "paint", new ThemeBlend(StyleState.Rest, StyleState.Hover, StyleState.Hover, .4f), true, 1);
            paint.Box(new(470, 650, 50, 30), "mix.light", new ThemeBlend(StyleState.Rest, StyleState.Hover, StyleState.Hover, .4f), false, 1);
            paint.EndWindow();
        });
    }

    internal static IEnumerable<DetailCase> All
    {
        get
        {
            foreach (int screen in (int[])[0, 1]) yield return new(Family, "the colour of the caller on screen " + screen, CallerColors, screen);
            foreach (int screen in (int[])[0, 1]) yield return new(Family, "content that changes with its state on screen " + screen, Contents, screen);
            foreach (int screen in (int[])[0, 1, 2]) yield return new(Family, "only one layer mixes on screen " + screen, Mixes, screen, Steady: screen == 1);
            int next = 0;
            foreach (WidgetState from in Enum.GetValues<WidgetState>())
            foreach (WidgetState to in Enum.GetValues<WidgetState>())
            {
                int number = next++;
                if (from == to)
                {
                    yield return new(Family, $"paint at {from}", s => s.At(330, () => ThemeDraw.Box(s.Batch, Box, "paint", from, number % 2 == 0, .9f)), number % 3);
                    continue;
                }
                float share = Shares[number % Shares.Length];
                yield return new(Family, $"paint from {from} to {to}", s => s.At(number % 2 == 0 ? 330 : 1790, () =>
                    ThemeDraw.Box(s.Batch, Box, "paint", new WidgetBlend(from, to, share), number % 4 == 0, .8f)), number % 4, Steady: number % 7 == 3);
            }
            foreach (string style in (string[])["sides.pair", "faint"])
            foreach (var (from, to, share) in ((WidgetState, WidgetState, float)[])
                [(WidgetState.Rest, WidgetState.Hover, .25f), (WidgetState.Hover, WidgetState.Rest, .75f), (WidgetState.Hover, WidgetState.Pressed, .4f),
                 (WidgetState.Pressed, WidgetState.Selected, .5f), (WidgetState.Rest, WidgetState.Pressed, 1), (WidgetState.Disabled, WidgetState.Selected, .5f)])
                yield return new(Family, $"{style} from {from} to {to}", s => s.At(470, () =>
                    ThemeDraw.Box(s.Batch, Box, style, new WidgetBlend(from, to, share))));
            foreach (var (name, share) in ((string, float)[])[("below 0", -1f), ("at 0", 0f), ("at 1", 1f), ("above 1", 2f), ("that is no number", float.NaN)])
                yield return new(Family, $"a share {name}", s => s.At(330, () =>
                    ThemeDraw.Box(s.Batch, Box, "paint", new WidgetBlend(WidgetState.Hover, WidgetState.Selected, share))));
            foreach (var (name, opacity) in ((string, float)[])[("below 0", -1f), ("at 0", 0f), ("above 1", 2f), ("that is no number", float.NaN)])
                yield return new(Family, $"an opacity {name}", s => s.At(330, () => ThemeDraw.Box(s.Batch, Box, "paint", WidgetState.Hover, true, opacity)));
            foreach (double time in (double[])[0, 249, 250, 1249, 1250, 1499])
                yield return new(Family, $"moving picture at {time}", s => s.At(time, () => ThemeDraw.Box(s.Batch, Box, "faint", WidgetState.Hover)));
            foreach (WidgetState state in Enum.GetValues<WidgetState>())
                yield return new(Family, $"words at {state}", s => s.At(330, () =>
                {
                    ThemeDraw.Label(s.Batch, Box, "paint", state, LocalizedText.Raw("Brass gear 17"), GuiAlign.Center);
                    ThemeDraw.Picture(s.Batch, Box with { Y = 130 }, "paint", state, s.Gear, new(.125f, .25f, .5f, .375f), new Color(.9f, .7f, .5f, .8f));
                    ThemeDraw.Icon(s.Batch, Box with { Y = 200, Height = 31 }, "mark", GuiAlign.Center);
                }), 1);
        }
    }
}
