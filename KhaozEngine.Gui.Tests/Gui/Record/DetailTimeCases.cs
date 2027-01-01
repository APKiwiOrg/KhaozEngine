using System;
using System.Collections.Generic;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;

namespace KhaozEngine.Tests.Gui;

/// <summary>Every frame of a change, the first one included.</summary>
internal static class DetailTimeCases
{
    private const string Family = "DetailTime";
    private static readonly Rect Box = new(40, 40, 90, 50);

    private static DetailCase Change(string name, params (double Time, StyleState State)[] frames) => new(Family, name, s =>
    {
        WidgetPart part = default;
        foreach (var (time, state) in frames)
            s.At(time, () =>
            {
                Xunit.Assert.True(WidgetPaint.TryOpen(s.Batch, out var paint));
                var box = paint.Begin(Box, "slow", state, ref part);
                paint.Label(box, "Ink", ref part);
                paint.End(box);
            });
    });

    internal static IEnumerable<DetailCase> All
    {
        get
        {
            const StyleState rest = StyleState.Rest, hover = StyleState.Hover, pressed = StyleState.Pressed, selected = StyleState.Selected, disabled = StyleState.Disabled;
            yield return Change("first frame of a change up to its end", (0, rest), (50, rest), (100, hover), (120, hover), (179, hover), (180, hover), (181, hover));
            yield return Change("the way back from the middle", (0, rest), (10, hover), (30, hover), (40, rest), (55, rest), (60, rest), (300, rest));
            yield return Change("a clock that goes back", (500, rest), (510, hover), (540, hover), (520, hover), (530, hover), (100, rest), (130, rest));
            yield return Change("a third state at less than the half", (0, rest), (10, hover), (49, hover), (49.5, pressed), (70, pressed), (210, pressed));
            yield return Change("a third state at exactly the half", (0, rest), (10, hover), (50, hover), (50, pressed), (90, pressed), (130, pressed));
            yield return Change("a third state at more than the half", (0, rest), (10, hover), (60, hover), (61, selected), (100, selected), (161, selected));
            yield return Change("a third state after the way back", (0, rest), (10, hover), (40, hover), (50, rest), (80, pressed), (100, pressed));
            yield return Change("a third state after the whole way back", (0, rest), (10, hover), (30, hover), (40, rest), (200, pressed), (240, pressed));
            yield return Change("a change that takes no time", (0, rest), (10, hover), (30, hover), (40, disabled), (41, rest), (70, rest));
            yield return Change("small steps of a long clock", (16_777_216.1, rest), (16_777_232.77, hover), (16_777_249.43, hover), (16_777_266.1, hover), (16_777_282.77, hover), (16_777_299.43, pressed),
                (16_777_316.1, pressed), (16_777_332.77, pressed));
        }
    }
}
