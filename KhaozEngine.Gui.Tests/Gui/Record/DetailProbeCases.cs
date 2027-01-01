using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using KhaozEngine.App;
using KhaozEngine.Gui;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;
using Xunit;

namespace KhaozEngine.Tests.Gui;

/// <summary>The parts that widgets share, each at the borders of what it takes.</summary>
internal static class DetailProbeCases
{
    private const string Family = "DetailProbes";
    private static readonly Vector4 Red = new(.9f, .2f, .1f, .8f), Blue = new(.1f, .3f, .9f, .7f), Clear = new(.5f, .6f, .7f, 0), Ruby = new(1, 0, 0, 1);

    private delegate void Probe(CanvasRecordScene scene, in WidgetPaint paint);

    private static DetailCase Case(string name, Probe draw, int screen = 0, double time = 330) => new(Family, name, s =>
    {
        void Paint()
        {
            Assert.True(WidgetPaint.TryOpen(s.Batch, out var paint));
            draw(s, paint);
        }
        s.At(time, Paint);
        s.Through(new SkewedViewport(1.25f, .8f, 7.5f, -3.25f), time + 900, Paint);
    }, screen);

    private static void Arcs(CanvasRecordScene s, in WidgetPaint paint)
    {
        int at = 0;
        foreach (string style in (string[])["ring", "ring.plain", "ring"])
        foreach (StyleState state in (StyleState[])[StyleState.Rest, StyleState.Hover, StyleState.Pressed, StyleState.Selected, StyleState.Disabled])
        {
            WidgetPart part = default;
            float inner = at % 4 == 0 ? 0 : 11 + at;
            s.Note("ink", RecordBits.Four(paint.Arc(new(60 + 90 * (at % 6), 60 + 90 * (at / 6)), inner, 30 + at, .2f * at, 1.1f, style, state, ref part)));
            at++;
        }
        foreach (string font in (string[])["deep.line", "text"]) paint.Line(s.Theme.Font(font), "Ag 42", new(700.25f, font.Length * 20), Blue, 1.25f);
        WidgetPart moving = default;
        paint.Arc(new(600, 60), 10, 30, .5f, 1, "ring", StyleState.Rest, ref moving);
        foreach (var (inner, outer, sweep) in new[] { (20f, 20f, 1f), (21f, 20f, 1f), (10f, 20f, 0f), (10f, 20f, -1f), (10f, 20f, float.NaN), (-5f, 20f, 1f), (.7f, 20f, 1f) })
        {
            WidgetPart part = default;
            s.Note("ink", RecordBits.Four(paint.Arc(new(600, 200), inner, outer, 0, sweep, "ring", StyleState.Hover, ref part)));
        }
    }

    private static void MixedArcs(CanvasRecordScene s)
    {
        StyleState[] states = [StyleState.Rest, StyleState.Hover, StyleState.Selected, StyleState.Disabled, StyleState.Pressed, StyleState.Rest];
        var parts = new WidgetPart[2];
        for (int i = 0; i < states.Length; i++)
        foreach (int after in (int[])[0, 30, 75])
            s.At(i * 200 + after, () =>
            {
                Assert.True(WidgetPaint.TryOpen(s.Batch, out var paint));
                s.Note("ink", RecordBits.Four(paint.Arc(new(100, 100), 20, 50, .3f, 1.5f, "ring", states[i], ref parts[0])));
                paint.Arc(new(300, 100), 0, 50, .3f, 1.5f, "ring.plain", states[i], ref parts[1]);
            });
    }

    private static void Fronts(CanvasRecordScene s, in WidgetPaint paint)
    {
        int at = 0;
        foreach (string style in (string[])["front.odd", "front.tall", "front.picture", "bare", "odd.mark", "come.go"])
        foreach (FillDirection direction in Enum.GetValues<FillDirection>())
        {
            WidgetPart part = default;
            paint.BarFront(new(20 + 60 * (at % 8), 20 + 50 * (at / 8), 33, 21), direction, style, .6f, ref part);
            at++;
        }
    }

    private static void Buttons(CanvasRecordScene s, in WidgetPaint paint)
    {
        int at = 0;
        foreach (string style in (string[])["odd", "odd.part", "bare"])
        foreach (var (width, height) in new[] { (150f, 40f), (64f, 40f), (45f, 40f), (30f, 25f), (19f, 30f), (70f, 14f) })
        foreach (var (icon, text) in new[] { ("mark", "Forge"), ("mark", ""), ("unknown", "Forge"), ("", "Forge"), (null, "Forge"), ("mark", "Forge of the north") })
        {
            WidgetPart part = default;
            paint.Button(new(10 + 160 * (at % 6), 10 + 45 * (at / 6 % 18), width, height), style, text, at % 3 == 0 ? StyleState.Hover : StyleState.Rest, .9f, at % 5 == 0 ? .75f : 1, ref part, endsWithDots: at % 7 == 0, icon: icon);
            at++;
        }
    }

    private static void Fields(CanvasRecordScene s, in WidgetPaint paint)
    {
        int at = 0;
        foreach (float scale in (float[])[1, .75f, 0, -1, float.NaN, float.PositiveInfinity])
        foreach (var (value, prefix, caret) in new[] { ("Iron", "", (string?)null), ("Iron bars of the north", "of ", "Iron b"), ("", "no ", "") })
        foreach (var (editing, selected, style) in new[] { (true, true, "mark.thin"), (false, false, "bare"), (true, false, "bare"), (false, true, "odd.mark") })
        {
            if (!(scale > 0) && at % 3 != 0) { at++; continue; }
            WidgetPart part = default, caretPart = default, selection = default;
            var box = paint.Begin(new(10 + 100 * (at % 8), 10 + 40 * (at / 8), 80, 30), "odd", StyleState.Hover, ref part, opacity: .8f);
            paint.FieldText(s.Font, box, value, prefix, editing, editing, selected, scale, ref caretPart, ref selection, style, "odd.part",
                at % 2 == 0 ? Red : null, at % 2 == 0 ? Blue : null, caret, at % 4 == 0 ? Blue : null);
            at++;
        }
        foreach (var (width, height) in new[] { (10f, 30f), (10.01f, 30f), (40f, 16f), (40f, 16.01f) })
        {
            WidgetPart part = default, caretPart = default, selection = default;
            paint.FieldText(s.Font, paint.Begin(new(500, 400, width, height), "odd", StyleState.Rest, ref part), "Iron", "", true, true, true, 1, ref caretPart, ref selection, "bare", "bare");
        }
    }

    private static void Runs(CanvasRecordScene s, in WidgetPaint paint)
    {
        Vector4 plain = new(.1f, .2f, .3f, 1), muted = new(.4f, .5f, .6f, 1), accent = new(.7f, .8f, .9f, 1);
        ColoredTextRun[] runs = [new("", Red), new("Ten ", plain), new("old", muted), new("", Blue), new(" nails", accent), new(" in red", Red), new(" and none", Clear)];
        string text = string.Concat(runs.Select(run => run.Text));
        float y = 20;
        foreach (float scale in (float[])[1, .7f])
        {
            paint.Lines(s.Font, text, runs, new(20, y += 25), scale, .9f, plain, muted, accent, Ruby);
            paint.Lines(s.Font, text, runs, new(20, y += 25), scale, .9f, plain, muted, accent);
            paint.Lines(s.Font, text, runs, new(20, y += 25), scale, .9f, plain, replacement: Blue);
            paint.Lines(s.Font, text, [new(text, Clear)], new(20, y += 25), scale, 1, plain, Clear, Clear, Blue);
        }
        foreach (float scale in (float[])[0, -1, float.NaN, float.PositiveInfinity, 1.5f]) paint.Line(s.Font, "Iron", new(300.25f, 40.4f), Ruby, scale);
        paint.Line(s.Font, "", new(300, 80), Ruby, 1);
        paint.Line(s.Font, "Iron", new(300, 80), Clear, 1);
        paint.Line(s.Font, "Iron", new(300, 110), Ruby with { W = -1 }, 1);
    }

    private static void Shapes(CanvasRecordScene s, in WidgetPaint paint)
    {
        Rect[] places = [new(20, 20, 31, 17), new(60, 20, 17, 31), new(100, 20, 0, 20), new(140, 20, 20, 0), new(180, 20, -4, 20), new(220, 20, 20, -4), new(260, 20, .5f, .5f)];
        foreach (Vector4 ink in (Vector4[])[Ruby, Red, Clear])
        foreach (Rect place in places)
        {
            paint.Solid(place, ink);
            paint.Arrow(place with { Y = 60 }, up: false, ink);
            paint.Arrow(place with { Y = 100 }, up: true, ink);
            paint.CloseIcon(place with { Y = 140 }, ink);
            paint.Image(place with { Y = 180 }, s.Gear, new(.25f, .5f, .5f, .25f), ink);
            paint.ContentPicture(paint.IconBox(ink == Red ? "paint" : "odd"), place with { Y = 220 }, s.Gear, new(.25f, .5f, .5f, .25f), (Color)ink);
        }
        int at = 0;
        foreach (float fraction in (float[])[-1, 0, .05f, .3f, .5f, .74f, 1, 2])
            paint.Cooldown(new(20 + 40 * at++, 260, 33, 21), fraction, fraction > .4f ? Red : null, opacity: .5f);
        paint.Cooldown(new(400, 260, 0, 0), .3f, null);
        WidgetPart part = default;
        var box = paint.Begin(new(20, 300, 60, 30), "odd", StyleState.Rest, ref part, opacity: .7f);
        paint.End(paint.Border(box, null));
        paint.End(paint.Border(box, Red, 2.5f));
        foreach (string icon in (string[])["mark", "unknown"])
        foreach (var (width, height) in new[] { (30f, 20f), (20f, 30f), (0f, 20f), (20f, 0f) })
            s.Note("icon", paint.Icon(box, icon, new(100 + width, 300, width, height), at++ % 2 == 0 ? Red : null, at % 3 == 0 ? Blue : null) ? "yes" : "no");
        foreach (string style in (string[])["odd", "bare", "front.picture", "front.tall", "paint", "ring.plain"])
        {
            Vector2 size = paint.IntrinsicSize(style), least = paint.Minimum(style);
            s.Note(style, $"{RecordBits.Four(new(size.X, size.Y, least.X, least.Y))}\t{paint.HasPicture(style)}\t{RecordBits.Four(new(paint.Gap(style), paint.ChangeMilliseconds(style), paint.HorizontalUnit, paint.VerticalUnit))}\t{RecordBits.Float(paint.Height(7))}");
            s.Note("hint", RecordBits.Four(paint.HintInk(box)));
            s.Note("ink", RecordBits.Four(paint.Ink(box)) + "\t" + RecordBits.Four(paint.Ink(box, Blue)) + "\t" + RecordBits.Four(paint.TextInk("deep.line", .5f)) + "\t" + RecordBits.Float(paint.TextUnits("deep.line")));
        }
    }

    private static void Edges(CanvasRecordScene s, in WidgetPaint paint)
    {
        int at = 0;
        foreach (Rect size in (Rect[])[new(0, 0, 30, 20), new(0, 0, 2, 20), new(0, 0, 20, 2), new(0, 0, 3, 3), new(0, 0, 20, 5), new(0, 0, 5, 20)])
        for (int n = 1; n < 18; n++)
        {
            Rect place = size with { X = 10 + 45 * (at % 15), Y = 10 + 35 * (at++ / 15) };
            paint.Box(place, "edge." + n.ToString(CultureInfo.InvariantCulture), (at % 4) switch
            {
                0 => ThemeBlend.At(StyleState.Hover),
                1 => new(StyleState.Rest, StyleState.Hover, StyleState.Hover, .4f),
                _ => ThemeBlend.At(StyleState.Rest),
            }, false, 1);
        }
    }

    private static void Scopes(CanvasRecordScene s)
    {
        s.At(330, () =>
        {
            Assert.True(WidgetPaint.TryOpen(s.Batch, out var paint));
            WidgetPart part = default;
            void Mark(in WidgetPaint to, float x, bool window = false)
            {
                to.End(to.Begin(new(x, 30, 24, 16), "glow.part", StyleState.Rest, ref part, window: window));
                s.Batch.Draw(s.Gear, new Rect(x, 60, 24, 16), Color.White);
                to.ResumeAfterSprites();
            }
            s.Batch.SetScissor(new Rect(10, 10, 300, 200));
            paint.BeginWindow(new(20, 20, 150, 100), front: false);
            s.Note("front", paint.FrontWindow.ToString());
            Mark(paint, 25, window: true);
            paint.BeginRegion(new(30, 25, 90, 60));
            Mark(paint, 50);
            paint.BeginClip(new(40, 28, -5, 40));
            paint.EndClip();
            paint.BeginClip(new(40, 28, 40, -5));
            paint.EndClip();
            paint.BeginClip(new(40, 28, 40, 40));
            Mark(paint, 60);
            s.Note("region", paint.EndRegion().ToString());
            Mark(paint, 90);
            s.Note("region", paint.EndRegion().ToString());
            s.Batch.SetScissor(new Rect(50, 20, 60, 90));
            Mark(paint, 100);
            paint.EndWindow();
            s.Note("front", paint.FrontWindow.ToString());
            Mark(paint, 130);
            paint.Flare(paint.Begin(new(160, 30, 24, 16), "glow.part", StyleState.Rest, ref part), .7f);
            paint.BeginWindow(new(200, 20, 50, 50));
            paint.BeginRegion(new(200, 25, 40, 30));
            paint.Flare(paint.Begin(new(205, 30, 24, 16), "glow.part", StyleState.Rest, ref part), .5f);
            paint.AbandonWindow();
            Mark(paint, 210);
            paint.BeginRegion(new(240, 25, 40, 30));
            paint.AbandonRegion();
            paint.AbandonWindow();
            paint.EndWindow();
            Mark(paint, 240);
            s.Batch.ClearScissor();
            Mark(paint, 320);
            paint.BeginWindow(new(20, 120, 100, 50));
            for (int i = 0; i < 31; i++) paint.BeginClip(new(20 + i, 120, 100, 50));
            s.Note("too many", ThemeFileCases.Refused(() => { if (WidgetPaint.TryOpen(s.Batch, out var more)) more.BeginClip(new(0, 0, 9, 9)); }));
            paint.End(paint.Begin(new(60, 125, 24, 16), "glow.part", StyleState.Rest, ref part));
            for (int i = 0; i < 31; i++) paint.EndClip();
            paint.EndWindow();
        });
        s.At(360, () => ThemeDraw.Box(s.Batch, new(20, 20, 30, 30), "glow.part"));
    }

    private static void Measures(CanvasRecordScene s, in WidgetPaint paint)
    {
        SpriteFont[] fonts = [s.Theme.Font("plain.line"), s.Theme.Font("deep.line", ThemePass.Points), s.Theme.Font("text", ThemePass.Pixels)];
        string[] lines = ["Iron", "", "A\ud83d\ude00b", "\ud83d\ude00", "\ud83d", "a\ude00\ud83db", "\ud83da"];
        foreach (SpriteFont font in fonts)
        foreach (string line in lines)
        {
            s.Note("caret", string.Join(',', Enumerable.Range(-1, line.Length + 3).Select(i => RecordBits.Float(WidgetPaint.CaretAdvance(font, line, i)))));
            s.Note("index", string.Join(',', ((float[])[-5, 0, 2, 4, 5.5f, 7, 9, 12, 16, 20, 25, 33, 60]).Select(x =>
                $"{WidgetPaint.IndexAtCaret(font, line, line.Length, x, 1)}.{WidgetPaint.IndexAtCaret(font, line, line.Length, x, .6f)}")));
        }
        foreach (SpriteFont? font in (SpriteFont?[])[null, .. fonts])
        {
            WidgetPart part = default;
            foreach (float width in (float[])[90, 91, 40, 0, -5, 90])
                s.Note("height", RecordBits.Float(WidgetPaint.WrappedLabelHeight(font, s.Batch, "odd", "Iron bars and brass gears", width, ref part)));
            s.Note("fonts", string.Join(',', ((SpriteFont?[])[WidgetPaint.PartFont(font, s.Batch, "odd.part"), WidgetPaint.PartFont(font, s.Batch, "paint", StyleState.Pressed), WidgetPaint.TextFont(font, s.Batch, "deep.line"), paint.Font(font, "paint", true, StyleState.Selected)])
                .Select(part => RecordBits.Float(part!.LineHeight) + ":" + RecordBits.Float(part.Measure("Ag 11").X))));
            if (font is not null) s.Note("lines", RecordBits.Four(new(font.LineHeight, font.Ascent, font.Measure("Ag 11").X, WidgetPaint.FontRevision(font) > 0 ? 1 : 0)));
            s.Note("gap", RecordBits.Float(WidgetPaint.Spacing("odd", font, s.Batch)));
            s.Note("content", WidgetPaint.Content(new(10, 20, 100, 60), "odd", font, s.Batch, 3, 4));
            s.Note("lines", WidgetPaint.Content(new(10, 20, 100, 60), "odd", font, s.Batch, 3, 4, multiline: true, StyleState.Hover));
            s.Note("no pad", WidgetPaint.Content(new(10, 20, 100, 60), "odd", null, null, 3, 4, multiline: true));
        }
        s.Note("size", RecordBits.Float(paint.TextWidth("deep.line", "Ag 11")) + "," + RecordBits.Float(paint.TextSize("deep.line", "Ag 11").Y));
        foreach (float desired in (float[])[0, 50, 50.01f, 50.0156f, 50.0157f, 52, 58, 70, 90, 200])
        {
            s.Note("fits", WidgetMetrics.LabelFits(desired, 50).ToString());
            foreach (float minimum in (float[])[0, 4, 12])
            {
                s.Note("sides", WidgetMetrics.FitSides(new(10, 5, 100, 30), new(25, 8, 50, 20), desired, minimum));
                s.Note("sides", WidgetMetrics.FitSides(new(10, 5, 60, 30), new(13, 8, 50, 20), desired, minimum));
                s.Note("sides", WidgetMetrics.FitSides(new(10, 5, 90, 30), new(40, 8, 50, 20), desired, minimum));
            }
        }
    }

    private static void Strips(CanvasRecordScene s)
    {
        var strip = new WidgetPartStrip();
        foreach (var (time, count, state, moved) in new[] { (0, 20, StyleState.Rest, 0), (20, 20, StyleState.Hover, 0), (60, 40, StyleState.Hover, 0), (80, 40, StyleState.Rest, 1), (100, 5, StyleState.Rest, 1), (120, 40, StyleState.Hover, 1), (140, 40, StyleState.Hover, 1) })
            s.At(time, () =>
            {
                Assert.True(WidgetPaint.TryOpen(s.Batch, out var paint));
                strip.BeginFrame();
                if (time == 60) strip.Reserve(70);
                for (int i = 0; i < count; i += i < 18 ? 1 : 7)
                {
                    Rect box = new(10 + 25 * i, 10 + (i == 3 ? moved : 0), 20, 20);
                    paint.Box(box, "slow", state, ref strip.Next(box, i == 4 && time > 30 ? "odd" : "slow", i));
                }
            });
    }

    private static void Presses(CanvasRecordScene s)
    {
        WidgetFrameState seen = default;
        WidgetPointerState pointer = default;
        var hand = new DetailHand(s);
        for (int i = 0; i < 5; i++)
            s.At(i * 20, () =>
            {
                Assert.True(WidgetPaint.TryOpen(s.Batch, out var paint));
                if (i == 1)
                {
                    hand.Press(new(30, 30));
                    seen = WidgetFrameState.From(s.Theme);
                    pointer = WidgetPointerState.Read(s.Theme, hand.Pointer, new(20, 20, 20, 20));
                }
                s.Note("seen", $"{paint.Current(seen)},{seen.Current(null)},{seen.Current(s.Theme)},{paint.Hovered(pointer)},{paint.Pressed(pointer)},{WidgetPointerState.Read(null, hand.Pointer, new(20, 20, 20, 20)).Hovered}");
                s.Note("later", $"{new WidgetFrameState(s.Theme, s.Theme.FrameNumber + 1).Current(s.Theme)},{new WidgetFrameState(null, s.Theme.FrameNumber).Current(s.Theme)}");
            });
    }

    private static void Units(CanvasRecordScene s)
    {
        s.Through(new SkewedViewport(.8f, .8f, 4, 6), 300, () =>
        {
            Assert.True(WidgetPaint.TryOpen(s.Batch, out var paint));
            paint.Line(s.Theme.Font("deep.line", ThemePass.Points), "Ag 42", new(20, 20), Red, 1);
            paint.Line(s.Theme.Font("deep.line", ThemePass.Design), "Ag 42", new(120, 20), Red, 1);
        });
        foreach (float unit in (float[])[1.5f, .75f])
            s.Through(new SkewedViewport(1.25f, 1.25f, 4, 6), 330, () =>
            {
                Assert.True(WidgetPaint.TryOpen(s.Batch, out var paint));
                Measures(s, paint);
            }, unit);
    }

    internal static IEnumerable<DetailCase> All =>
    [
        Case("arcs in every state", Arcs), Case("arcs in a larger window", Arcs, 1), new(Family, "arcs that change", MixedArcs), new(Family, "arcs that change under a glow held still", MixedArcs, Steady: true), Case("marks at the end of a bar", Fronts), Case("buttons with and without icons", Buttons),
        Case("words in a field", Fields), Case("lines in many colours", Runs), Case("lines in many colours in a larger window", Runs, 1), Case("small shapes", Shapes), Case("small shapes in a larger window", Shapes, 1), Case("borders on some sides", Edges),
        new(Family, "regions and windows out of order", Scopes), Case("measures", Measures), Case("measures in a larger window", Measures, 1), new(Family, "measures with another scale", Units), new(Family, "parts that move in a strip", Strips), new(Family, "a press that grows old", Presses),
    ];
}
