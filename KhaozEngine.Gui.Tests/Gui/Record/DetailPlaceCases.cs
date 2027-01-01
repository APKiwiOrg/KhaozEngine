using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.App;
using KhaozEngine.Gui;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;

namespace KhaozEngine.Tests.Gui;

/// <summary>Places and sizes at their borders.</summary>
internal static class DetailPlaceCases
{
    private const string Family = "DetailPlaces";
    private static LocalizedText Text(string value) => LocalizedText.Raw(value);

    private static DetailCase Boxes(string name, int screen, params Rect[] bounds) => new(Family, name, s => s.At(330, () =>
    {
        foreach (Rect box in bounds)
        {
            ThemeDraw.Box(s.Batch, box, "paint", WidgetState.Selected);
            ThemeDraw.Box(s.Batch, box, "paint", WidgetState.Pressed);
            ThemeDraw.Box(s.Batch, box, "sides.pair", WidgetState.Rest);
        }
    }), screen);

    private static void Direct(CanvasRecordScene s)
    {
        ThemeDraw.Box(s.Batch, new(31, 27, 64, 41), "paint", WidgetState.Hover);
        ThemeDraw.Label(s.Batch, new(101, 30, 77, 38), "paint", WidgetState.Rest, Text("Skew"), GuiAlign.Right);
        ThemeDraw.Text(s.Batch, new(31, 80, 90, 30), "deep.line", Text("Ag 42"), GuiAlign.Left);
        foreach (GuiAlign align in Enum.GetValues<GuiAlign>())
        {
            s.Note("icon", ThemeDraw.Icon(s.Batch, new(130 + 40 * (int)align, 80, 37, 21), "mark", align) ? "yes" : "no");
            s.Note("icon", ThemeDraw.Icon(s.Batch, new(130 + 40 * (int)align, 110, 17, 31), "mark", align, new Color(.5f, .25f, 1, .5f)) ? "yes" : "no");
        }
        s.Note("no-icon", ThemeDraw.Icon(s.Batch, new(0, 0, 9, 9), "unknown") ? "yes" : "no");
        s.Note("key", ThemeDraw.Key(s.Batch, new(33.5f, 130.25f), Text("Shift")));
        s.Note("key", ThemeDraw.Key(s.Batch, new(33.5f, 170.25f), Text("")));
        ThemeDraw.Picture(s.Batch, new(140, 150, 61, 43), "paint", WidgetState.Disabled, s.Gear, new(0, 0, 1, 1), new Color(1, 1, 1, 0));
        ThemeDraw.Picture(s.Batch, new(140, 150, 61, 43), "paint", WidgetState.Disabled, s.Gear, new(.5f, .25f, .25f, .5f), new Color(.5f, .75f, 1, .5f));
        ThemeDraw.Picture(s.Batch, new(140, 150, 61, 43), "odd", WidgetState.Hover, s.Gear, new(0, 0, 1, 1), Color.White, new Rect(150, 160, 0, 20));
        ThemeDraw.Picture(s.Batch, new(140, 150, 61, 43), "odd", WidgetState.Hover, s.Gear, new(0, 0, 1, 1), Color.White, new Rect(150, 160, 20, 0));
    }

    internal static IEnumerable<DetailCase> All
    {
        get
        {
            yield return Boxes("boxes without width or height", 0, new(20, 20, 0, 30), new(60, 20, 30, 0), new(100, 20, 0, 0), new(20, 60, -5, 30), new(60, 60, 30, -5));
            yield return Boxes("boxes smaller than a pixel", 1, new(20.3f, 20.3f, .2f, 9), new(60.3f, 20.3f, 9, .2f), new(100.5f, 20.5f, .2f, .2f));
            yield return Boxes("boxes outside the top and the left", 1, new(-40.5f, -20.5f, 37, 29), new(-3.5f, 11.5f, 9, 7));
            yield return Boxes("boxes smaller than the cuts of their pictures", 0, new(20, 20, 7, 30), new(60, 20, 30, 6), new(100, 20, 9, 7), new(130, 20, 10, 8), new(160, 20, 5, 8));
            yield return Boxes("boxes as large as their pictures", 0, new(20, 20, 9, 7), new(60, 20, 7, 16), new(100, 20, 16, 7), new(140, 20, 5, 4), new(180, 20, 3, 2));
            foreach (int screen in (int[])[0, 3, 4, 5, 6, 7])
                yield return new(Family, "direct calls on screen " + screen, s => s.At(330, () => Direct(s)), screen);
            yield return new(Family, "a pass with two sizes that starts outside", s => s.Through(new SkewedViewport(1.25f, .75f, -13.5f, -7.25f), 330, () => Direct(s)));
            yield return new(Family, "a pass with two sizes that starts inside", s => s.Through(new SkewedViewport(.8f, 1.6f, 21.75f, 9.5f), 1790, () => Direct(s)), 1);
        }
    }
}
