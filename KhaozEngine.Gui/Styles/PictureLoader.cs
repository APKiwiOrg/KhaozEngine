using System;
using System.Collections.Generic;
using System.Numerics;

namespace KhaozEngine.Gui.Styles;

/// <summary>Checks every picture of a theme against its description, from the first bytes of its file.</summary>
internal static class PictureLoader
{
    // Two rounded numbers can add up to a little more than the picture that they divide.
    private const double PixelRounding = 0.001;

    internal static ThemePicture[] Load(Dictionary<string, RawPicture> raws, List<ThemeFileStamp>? stamps = null)
    {
        var pictures = new ThemePicture[raws.Count];
        long pixels = 0;
        int index = 0;
        foreach ((string name, RawPicture raw) in raws)
        {
            ThemeFile file = raw.Folder.Find(raw.File.Value, ThemeLimit.PictureBytes, raw.File.Place);
            stamps?.Add(file.Stamp());
            (int width, int height) = ReadSides(file, raw);
            pixels += (long)width * height;
            if (pixels > ThemeLimits.PicturePixels) throw ThemeRefusedException.Past(raw.Place, ThemeLimit.PicturePixels, pixels, file.RelativePath);
            pictures[index++] = Describe(name, raw, file, width, height);
        }
        return pictures;
    }

    private static (int Width, int Height) ReadSides(ThemeFile file, RawPicture raw)
    {
        Span<byte> start = stackalloc byte[PngHeader.Length];
        int read = file.ReadStart(start);
        if (!PngHeader.TryRead(start[..read], out uint width, out uint height))
            throw ThemeRefusedException.OfFile(raw.File.Place, ThemeRefusal.PictureForm, file.RelativePath, "this is no PNG.");
        uint longer = Math.Max(width, height);
        if (longer > ThemeLimits.PictureSide) throw ThemeRefusedException.Past(raw.File.Place, ThemeLimit.PictureSide, longer, file.RelativePath);
        return ((int)width, (int)height);
    }

    private static ThemePicture Describe(string name, RawPicture raw, ThemeFile file, int width, int height)
    {
        PictureFrames frames = raw.Frames;
        if (frames.Columns > frames.Count || width % frames.Columns != 0 || height % frames.Rows != 0)
            throw ThemeRefusedException.At(raw.Place.Under("frames"), ThemeRefusal.FramesUneven, "the columns and rows of the frames must divide the picture evenly.");
        double density = raw.Density, wide = width / frames.Columns / density, high = height / frames.Rows / density;
        ThemeEdges cut = raw.Cut, margin = raw.Margin;
        double cutAcross = (double)cut.Left + cut.Right, cutDown = (double)cut.Top + cut.Bottom;
        double middleAcross = (wide - cutAcross) * density, middleDown = (high - cutDown) * density;
        if (middleAcross < -PixelRounding || middleDown < -PixelRounding)
            throw ThemeRefusedException.At(raw.Place.Under("cut"), ThemeRefusal.CutTooLarge, "the cuts are larger than the picture.");
        if ((wide - margin.Left - margin.Right) * density <= PixelRounding || (high - margin.Top - margin.Bottom) * density <= PixelRounding)
            throw ThemeRefusedException.At(raw.Place.Under("over"), ThemeRefusal.MarginTooLarge, "the margin leaves nothing of the picture.");
        PartsDirection direction = PartsDirection.None;
        if (raw.Parts > 1)
        {
            CheckMargin(cut.Left, margin.Left, 0, raw);
            CheckMargin(cut.Top, margin.Top, 1, raw);
            CheckMargin(cut.Right, margin.Right, 2, raw);
            CheckMargin(cut.Bottom, margin.Bottom, 3, raw);
            if (raw.Parts == 3)
            {
                if (cutAcross == cutDown)
                    throw ThemeRefusedException.At(raw.Place.Under("cut"), ThemeRefusal.PartsDirectionUnknown, "three parts lie along the longer cut, and these are equal.");
                direction = cutAcross > cutDown ? PartsDirection.SideBySide : PartsDirection.OneAboveTheOther;
            }
            bool across = direction != PartsDirection.OneAboveTheOther, down = direction != PartsDirection.SideBySide;
            if (raw.Repeats && ((across && middleAcross < 1 - PixelRounding) || (down && middleDown < 1 - PixelRounding)))
                throw ThemeRefusedException.At(raw.Place.Under("middle"), ThemeRefusal.MiddleMissing, "the cuts leave less than one pixel of the file as the middle that repeats.");
        }
        var size = new Vector2((float)(wide - margin.Left - margin.Right), (float)(high - margin.Top - margin.Bottom));
        return new ThemePicture(name, file, width, height, raw.Density, size, margin, cut, raw.Parts, direction, raw.Repeats, frames);
    }

    private static void CheckMargin(float cut, float margin, int side, RawPicture raw)
    {
        if (cut > 0 && margin > cut)
            throw ThemeRefusedException.At(raw.Place.Under("over").At(side), ThemeRefusal.MarginPastCut, "the margin is larger than the cut on this side, so the middle would repeat the shadow.");
    }
}
