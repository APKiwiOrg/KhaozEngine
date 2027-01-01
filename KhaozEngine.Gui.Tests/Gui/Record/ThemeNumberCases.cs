using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D.Internal;

namespace KhaozEngine.Tests.Gui;

/// <summary>Inks, letters and picture sides worked out from numbers alone, up to the largest that the canvas takes.</summary>
internal static class ThemeNumberCases
{
    private static void Inks(StringBuilder output)
    {
        Vector4[] inks = [new(.9f, .2f, .1f, .8f), new(.3f, .7f, .6f, .35f), new(.1f, .5f, .9f, 1), new(.4f, .6f, .2f, 0), default];
        foreach (Vector4 from in inks)
        foreach (Vector4 to in inks)
        foreach (float share in (float[])[0, .3f, .5f, 1])
            output.Append("ink=").Append(RecordBits.Four(ThemeInk.Blend(from, to, share))).Append('\n');
    }

    private static string Edge(float width, Vector4 color) => RecordBits.Float(width) + "/" + RecordBits.Four(color);

    private static string Shade(CanvasTextShadow shadow) => $"{RecordBits.Float(shadow.Offset.X)},{RecordBits.Float(shadow.Offset.Y)},{RecordBits.Float(shadow.Soft)}/{RecordBits.Four(shadow.Color)}";

    private static void Letters(StringBuilder output)
    {
        ThemeShadow clear = new(new(3, -2), 4, 0, new Color(10, 20, 30, 0)), faint = new(new(-1, 5), 2, 0, new Color(40, 50, 60, 1)), strong = new(new(1e9f, -1e9f), 1e9f, 0, new Color(70, 80, 90, 200));
        foreach (float size in (float[])[1, 15, 1e9f])
        foreach (float factor in (float[])[.5f, 1, 1.5f, 1e6f])
        {
            var look = new TextLook { Size = size, LineHeight = size * 1.3f, Spacing = -size, Thicken = size / 9, OutlineWidth = size / 7, OutlineColor = new Color(200, 100, 50, 128), HasShadow = true, Shadow = clear, SecondShadow = faint };
            CanvasTextFormat style = ThemeTextFormat.CanvasStyle(look, factor);
            CanvasTextOutline outline = ThemeTextFormat.Outline(look, factor, .5f);
            CanvasTextShadows shadows = ThemeTextFormat.Shadows(look, factor, .5f, new(7, 9)), strongest = ThemeTextFormat.Shadows(look with { Shadow = strong, SecondShadow = clear }, factor, 1, new(7, 9));
            output.Append("letters=").AppendJoin(',', RecordBits.Float(style.Size), RecordBits.Float(style.Spacing), RecordBits.Float(style.Thicken)).Append('\t').Append(Edge(outline.Width, outline.Color))
                .Append('\t').AppendJoin('\t', Shade(shadows.First), Shade(shadows.Second), Shade(strongest.First), Shade(strongest.Second)).Append('\n');
        }
        foreach (double units in (double[])[-1e12, -40, -.5, 0, .5, 40, 1e12])
            output.Append(CultureInfo.InvariantCulture, $"pixels={units}\t").Append(RecordBits.Float(ThemeTextFormat.Pixels(units, 1.5f))).Append('\t').Append(RecordBits.Float(ThemeTextFormat.BaselineAt(units, 3.25, 1.5f))).Append('\n');
    }

    private static void Sides(StringBuilder output)
    {
        (float, float)[] margins = [(0, 0), (1, 2), (3, 0)], cuts = [(0, 0), (2, 4), (6, 1)];
        foreach (float size in (float[])[.4f, 7, 1e30f])
        foreach (var (near, far) in margins)
        foreach (var (first, last) in cuts)
        {
            output.Append(CultureInfo.InvariantCulture, $"side={size}\t{near},{far}\t{first},{last}\t");
            foreach (float factor in (float[])[.1f, .5f, 1, 4f / 3, 2])
            foreach (bool repeat in (bool[])[false, true])
            foreach (bool raster in (bool[])[false, true])
            {
                ThemePictureAxis axis = ThemePictureAxis.Create(size, near, far, first, last, factor, repeat, raster);
                output.Append(CultureInfo.InvariantCulture, $" {axis.MarginStart}.{axis.CutStart}.{axis.Middle}.{axis.CutEnd}.{axis.MarginEnd}");
                if (size > 100 || factor is .5f or 2 || repeat) continue;
                output.Append('(').AppendJoin(',', axis.SampleEdges((int)MathF.Ceiling(size + near + far), 1, near, far, first, last).Select(edge => RecordBits.Float((float)edge))).Append(')');
            }
            output.Append('\n');
        }
        foreach (PartsDirection direction in Enum.GetValues<PartsDirection>())
        foreach (int parts in (int[])[1, 3, 9])
        foreach (bool repeat in (bool[])[false, true])
        {
            var picture = new ThemePicture("a", null!, 9, 9, 1, new(6, 7), default, new(3, 4, 3, 3), parts, direction, repeat, new(1, 1, 0));
            ThemePictureLayout layout = ThemePictureLayout.Create(picture, 1);
            output.Append(CultureInfo.InvariantCulture, $"picture={direction},{parts},{repeat}\t{layout.X.Pixels},{layout.Y.Pixels}\t{layout.RepeatX},{layout.RepeatY}\t{layout.Period.X},{layout.Period.Y}\n");
        }
    }

    private static void Fits(StringBuilder output)
    {
        foreach (float more in (float[])[-1, 0, 1f / 128, 1f / 64, 1f / 32])
            output.Append(CultureInfo.InvariantCulture, $"label={more}\t{WidgetMetrics.LabelFits(16 + more, 16)}\n");
    }

    private static void Reopened(StringBuilder output)
    {
        var steps = new ThemeSteps(true, 100, new(20, -12), 80, 50, 20);
        ThemeMotion motion = default;
        foreach (var (open, clock) in new[] { (true, 0), (true, 150), (false, 150), (true, 150), (true, 160), (true, 170), (false, 200), (true, 230), (true, 240) })
        {
            motion.Advance(open, clock, steps);
            output.Append(CultureInfo.InvariantCulture, $"motion={open},{clock}\t").Append(RecordBits.Four(new(motion.Share, motion.Offset.X, motion.Offset.Y, 0))).Append('\n');
        }
    }

    internal static IEnumerable<(string, Action<StringBuilder>)> All =>
        [("inks between two states", Inks), ("letters up to the limits", Letters), ("sides of pictures in pixels", Sides), ("a motion that turns round without time", Reopened), ("labels that just fit", Fits)];
}
