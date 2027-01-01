using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;

namespace KhaozEngine.Tests.Gui;

/// <summary>Changes, steps and line layouts through many steps, with the number of times that text was broken anew.</summary>
internal static class ThemeMotionCases
{
    private static Func<int, int> Chance(uint seed) => range => (int)((seed = seed * 1_664_525 + 1_013_904_223) >> 16) % range;

    private static void Changes(StringBuilder output)
    {
        for (uint walk = 1; walk <= 6; walk++)
        {
            Func<int, int> next = Chance(walk);
            ThemeTransition change = default;
            double now = walk * 100;
            for (int step = 0; step < 60; step++)
            {
                now += new[] { 0, 10, 16.5, 25, 50, 50, 100, 250, -30 }[next(9)];
                var state = (StyleState)next(step % 3 == 0 ? 5 : 2);
                float duration = new[] { 100f, 50, 200, 0 }[next(12) / 3];
                ThemeBlend blend = change.Advance(state, duration, now);
                output.Append(CultureInfo.InvariantCulture, $"blend={state},{duration}\t{blend.From},{blend.To},{blend.Current}\t").Append(RecordBits.Float(blend.Share)).Append('\n');
            }
        }
    }

    private static void Steps(StringBuilder output)
    {
        for (uint walk = 1; walk <= 8; walk++)
        {
            Func<int, int> next = Chance(walk);
            ThemeMotion motion = default;
            double clock = walk * 100;
            if (walk % 2 == 0) motion.Snap(walk % 4 == 0);
            bool open = false;
            for (int step = 0; step < 40; step++)
            {
                clock += new[] { 0, 10, 16.5, 25, 50, 90, 200, -20 }[next(8)];
                if (next(4) == 0) open = !open;
                var steps = new ThemeSteps(next(15) != 0, new[] { 100f, 100, 130, 0 }[next(4)], new(20, -12), new[] { 80f, 80, 60, 0 }[next(4)], 50, 20);
                motion.Advance(open, clock, steps);
                output.Append(CultureInfo.InvariantCulture, $"motion={open},{steps.Enabled},{steps.Come},{steps.Go}\t").Append(RecordBits.Float(motion.Share)).Append('\t')
                    .Append(RecordBits.Float(motion.Offset.X)).Append(',').Append(RecordBits.Float(motion.Offset.Y)).Append('\t').Append(RecordBits.Float(steps.Exit)).Append('\n');
            }
        }
    }

    private static void Pulses(StringBuilder output)
    {
        foreach (ThemePulse pulse in (ThemePulse[])[default, new(.2f, .7f, 900), new(0, 1, 1000)])
        foreach (double time in (double[])[0, 1, 224, 225, 450, 675, 899, 900, 1000, 1350, 5_000_000.5])
            output.Append(CultureInfo.InvariantCulture, $"pulse={pulse.Time},{time}\t").Append(RecordBits.Float(pulse.Strength(time, false))).Append(',').Append(RecordBits.Float(pulse.Strength(time, true))).Append('\n');
    }

    private static void Lines(StringBuilder output)
    {
        using var stage = new ThemeAssetCases.Stage();
        using ThemeAssets assets = stage.Open(notices: false);
        int Row(string name) => assets.Styles.Row(assets.Styles.Text(name));
        const string words = "Iron bars  and brass gears for the gate", same = "Iron bars  and brass gears for the hall";
        var layout = new ThemeTextLayout();
        void Show(string name, ThemeTextLayout of)
        {
            output.Append(CultureInfo.InvariantCulture, $"{name}\tbreaks={of.BreakCount}\tsize=").Append(RecordBits.Float(of.Size.X)).Append(',').Append(RecordBits.Float(of.Size.Y))
                .Append("\tline=").Append(RecordBits.Four(new(of.LineHeight, of.Baseline, of.Ascent, of.Height))).Append("\twidths=")
                .AppendJoin(',', Enumerable.Range(0, of.Lines.Count).Select(i => RecordBits.Float(of.Lines.Width(i)))).Append('\n');
        }
        void Try(string name, string text = words, string row = "plain.line", float width = 90, int lines = 3, bool? wrap = true, float scale = 1, bool spaces = false, bool dots = false)
        {
            for (int turn = 0; turn < 2; turn++)
            {
                layout.Prepare(assets, Row(row), text, width, lines, wrap, scale, spaces, dots);
                Show(name, layout);
            }
        }
        Try("first");
        Try("other words of the same length", same);
        Try("other style", same, "deep.line");
        Try("other style of the same font", same);
        Try("other width", same, width: 91);
        Try("other count of lines", same, width: 91, lines: 2);
        Try("dots at the end", same, width: 91, lines: 2, dots: true);
        Try("kept spaces", same, width: 91, lines: 2, dots: true, spaces: true);
        Try("other scale", same, width: 91, lines: 2, dots: true, spaces: true, scale: .5f);
        Try("one line", same, width: 91, lines: 2, dots: true, spaces: true, scale: .5f, wrap: false);
        Try("dots that go away", same, width: 91, lines: 2, spaces: true, scale: .5f, wrap: false);
        Try("spaces that go away", same, width: 91, lines: 2, scale: .5f, wrap: false);
        Try("back to the first");
        Try("wrap from the style", row: "wrap.line", wrap: null);
        Try("no wrap from the style", wrap: null);
        Try("dots from the style", row: "dots.line", wrap: null, width: 60);
        Try("no lines at all", lines: 0);
        Try("nothing to say", "");
        Try("no room", width: 0);
        Try("less than no room", width: -5);
        Try("wide", width: 1e9f);
        assets.FrameFactor = 1.5f;
        Try("larger window", width: 1e9f);
        assets.Styles.Compact = true;
        Try("small sizes", width: 1e9f);
        Try("first in the larger window");
        foreach (float height in (float[])[0, 19, 20, 38, 39, 40, 58.4f, 58.5f, 1000, 1e30f])
        {
            ThemeTextLayout shown = layout.ForDrawing(assets, Row("plain.line"), words, 90, height, 3, true);
            output.Append(ReferenceEquals(shown, layout) ? "whole" : "cut");
            Show(FormattableString.Invariant($" height {height}"), shown);
        }
        ThemeTextLayout changed = layout.ForDrawing(assets, Row("plain.line"), same, 90, 20, 3, true, .9f, keepSpaces: true, endsWithDots: true);
        Show("cut with all choices", changed);
        output.Append("negative=").Append(ThemeFileCases.Refused(() => layout.Prepare(assets, 0, words, 90, -1))).Append('\n');
    }

    internal static IEnumerable<(string, Action<StringBuilder>)> All =>
        [("walks through changes", Changes), ("walks through steps", Steps), ("pulses", Pulses), ("lines that are kept and broken again", Lines)];
}
