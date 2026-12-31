using System;
using System.Numerics;

namespace KhaozEngine.Gui.Styles;

internal readonly record struct ThemePictureAxis(int MarginStart, int CutStart, int Middle, int CutEnd, int MarginEnd)
{
    internal int Pixels => CutStart + Middle + CutEnd;
    internal int Inner => Pixels - MarginStart - MarginEnd;

    internal static ThemePictureAxis Create(float size, float marginStart, float marginEnd, float cutStart, float cutEnd,
        float factor, bool repeat, bool raster = false)
    {
        int firstMargin = Round(marginStart * factor), lastMargin = Round(marginEnd * factor);
        int firstCut = Math.Max(firstMargin, Round(cutStart * factor));
        int lastCut = Math.Max(lastMargin, Round(cutEnd * factor));
        double middle = (double)size + marginStart + marginEnd - Math.Max(cutStart, marginStart) - Math.Max(cutEnd, marginEnd);
        int middlePixels = raster
            ? Math.Max(0, Round(((double)size + marginStart + marginEnd) * factor) - firstCut - lastCut)
            : Round(Math.Max(0, middle) * factor);
        if (repeat || firstCut + middlePixels + lastCut == firstMargin + lastMargin)
            middlePixels = Math.Max(1, middlePixels);
        return new(firstMargin, firstCut, middlePixels, lastCut, lastMargin);
    }

    internal double[] SampleEdges(int sourcePixels, float density, float marginStart, float marginEnd, float cutStart, float cutEnd)
    {
        double nearMargin = Math.Min(sourcePixels, (double)marginStart * density);
        double farMargin = Math.Max(nearMargin, sourcePixels - (double)marginEnd * density);
        double nearCut = Math.Clamp((double)Math.Max(cutStart, marginStart) * density, nearMargin, farMargin);
        double farCut = Math.Clamp(sourcePixels - (double)Math.Max(cutEnd, marginEnd) * density, nearCut, farMargin);
        Span<double> source = [0, nearMargin, nearCut, farCut, farMargin, sourcePixels];
        Span<int> target = [0, MarginStart, CutStart, CutStart + Middle, Pixels - MarginEnd, Pixels];
        var edges = new double[Pixels + 1];
        for (int segment = 0; segment < target.Length - 1; segment++)
        {
            int start = target[segment], end = target[segment + 1];
            for (int i = start; i < end; i++)
                edges[i] = source[segment] + (source[segment + 1] - source[segment]) * (i - start) / (end - start);
        }
        edges[0] = 0;
        edges[^1] = sourcePixels;
        return edges;
    }

    private static int Round(double pixels) => (int)ThemePixels.Round(Math.Min(pixels, int.MaxValue / 8d));
}

internal readonly record struct ThemePictureLayout(ThemePictureAxis X, ThemePictureAxis Y, bool RepeatX, bool RepeatY)
{
    internal Vector4 Margins => new(X.MarginStart, Y.MarginStart, X.MarginEnd, Y.MarginEnd);
    internal Vector4 Cuts => new(X.CutStart, Y.CutStart, X.CutEnd, Y.CutEnd);
    internal Vector2 Inner => new(X.Inner, Y.Inner);
    internal Vector2 Period => new(RepeatX ? X.Middle : 0, RepeatY ? Y.Middle : 0);

    internal static ThemePictureLayout Create(ThemePicture picture, float factor, bool raster = false)
    {
        bool repeatX = picture.RepeatsMiddle && picture.Parts > 1 && picture.Direction != PartsDirection.OneAboveTheOther;
        bool repeatY = picture.RepeatsMiddle && picture.Parts > 1 && picture.Direction != PartsDirection.SideBySide;
        ThemeEdges margin = picture.Margin, cut = picture.Parts > 1 ? picture.Cut : default;
        return new(
            ThemePictureAxis.Create(picture.Size.X, margin.Left, margin.Right, cut.Left, cut.Right, factor, repeatX, raster),
            ThemePictureAxis.Create(picture.Size.Y, margin.Top, margin.Bottom, cut.Top, cut.Bottom, factor, repeatY, raster),
            repeatX, repeatY);
    }
}
