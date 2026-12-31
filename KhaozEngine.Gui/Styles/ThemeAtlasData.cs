using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Render2D;

namespace KhaozEngine.Gui.Styles;

internal readonly record struct ThemeAtlasImage(ThemePicture Picture, ThemePictureLayout Layout, int Page, Vector4[] Frames)
{
    internal ThemePictureLayout? Raster { get; init; }
    internal Vector4 Tone { get; init; }

    internal Vector4 Frame(double milliseconds, bool steady)
    {
        if (steady || Frames.Length == 1) return Frames[0];
        double period = 1000d * Frames.Length / Picture.Frames.PerSecond;
        double cycle = milliseconds % period;
        return Frames[Math.Min(Frames.Length - 1, (int)(cycle * Picture.Frames.PerSecond / 1000))];
    }
}

internal readonly record struct ThemeAtlasPixels(ThemeFile Source, int Width, int Height, byte[] Pixels);

internal sealed record ThemeAtlasData(ThemeAtlasImage[] Images, ThemeAtlasPixels[] Pages)
{
    internal float Factor { get; init; }
    internal const int MaxSide = 8192;
    private const long MaxPixels = 128_000_000;
    private const long DecodePeak = 384L << 20;

    private readonly record struct Card(int Picture, int Frame, ThemeAtlasRect Rect);

    internal static ThemeAtlasData Build(Theme theme, float factor, int maxSide = MaxSide,
        ImageRgba[]? sources = null)
    {
        if (!float.IsFinite(factor) || factor <= 0) throw new ArgumentOutOfRangeException(nameof(factor));
        var images = new ThemeAtlasImage[theme.Pictures.Length];
        var layouts = new ThemePictureLayout[images.Length];
        var rasters = new ThemePictureLayout[images.Length];
        var placements = new ThemeAtlasRect[images.Length][];
        List<int>[] groups = [.. new ThemeAtlasGroups(theme).Groups()];
        foreach (List<int> group in groups)
            SetLayouts(theme, factor, maxSide, group, layouts, rasters);
        long total = 0;
        for (int i = 0; i < images.Length; i++)
        {
            ThemePicture picture = theme.Pictures[i];
            ThemePictureLayout layout = rasters[i];
            if (layout.X.Pixels + 2 > maxSide || layout.Y.Pixels + 2 > maxSide) throw CannotFit(picture.File);
            total += (layout.X.Pixels + 2L) * (layout.Y.Pixels + 2L) * picture.Frames.Count;
            if (total > MaxPixels) throw CannotFit(picture.File);
            placements[i] = new ThemeAtlasRect[picture.Frames.Count];
        }

        var pages = new List<ThemeAtlasPage>();
        var pageSources = new List<ThemeFile>();
        int[] pageOf = new int[images.Length];
        foreach (Card[] group in Cards(theme, groups, rasters))
        {
            ThemeAtlasRect[] sizes = Array.ConvertAll(group, static card => card.Rect);
            var placed = new ThemeAtlasRect[sizes.Length];
            int page = pages.FindIndex(page => page.TryPlace(sizes, placed, grow: false));
            if (page < 0)
            {
                var fresh = new ThemeAtlasPage(maxSide);
                var freshPlacements = new ThemeAtlasRect[sizes.Length];
                bool fits = fresh.TryPlace(sizes, freshPlacements, grow: true);
                int budget = fits ? fresh.Width * fresh.Height : int.MaxValue;
                page = pages.FindIndex(page => page.TryPlace(sizes, placed, grow: true, growthBudget: budget));
                if (page < 0)
                {
                    ThemeFile first = theme.Pictures[group[0].Picture].File;
                    if (!fits) throw CannotFit(first);
                    page = pages.Count;
                    pages.Add(fresh);
                    pageSources.Add(first);
                    placed = freshPlacements;
                }
            }
            for (int i = 0; i < group.Length; i++)
            {
                Card card = group[i];
                pageOf[card.Picture] = page;
                placements[card.Picture][card.Frame] = placed[i];
            }
        }

        total = 0;
        for (int page = 0; page < pages.Count; page++)
        {
            total += (long)pages[page].Width * pages[page].Height;
            if (total > MaxPixels) throw CannotFit(pageSources[page]);
        }
        var output = new ThemeAtlasPixels[pages.Count];
        for (int i = 0; i < pages.Count; i++)
        {
            ThemeAtlasPage page = pages[i];
            output[i] = new(pageSources[i], page.Width, page.Height, new byte[checked(page.Width * page.Height * 4)]);
        }

        for (int i = 0; i < images.Length; i++)
        {
            ThemePicture picture = theme.Pictures[i];
            ThemeAtlasPixels page = output[pageOf[i]];
            ImageRgba decoded = sources is null ? default : sources[i];
            if (decoded.Pixels is null)
            {
                decoded = Decode(picture);
                if (sources is not null) sources[i] = decoded;
            }
            var frames = new Vector4[placements[i].Length];
            for (int frame = 0; frame < frames.Length; frame++)
            {
                ThemeAtlasRect rect = placements[i][frame];
                frames[frame] = rect.Uv(page.Width, page.Height);
                ThemePictureResampler.Write(picture, rasters[i], decoded, frame, page.Pixels, page.Width, rect);
            }
            images[i] = new(picture, layouts[i], pageOf[i], frames) { Raster = rasters[i], Tone = ThemePictureTone.Sample(decoded) };
        }
        return new(images, output) { Factor = factor };
    }

    private static void SetLayouts(Theme theme, float factor, int maxSide, List<int> group,
        ThemePictureLayout[] layouts, ThemePictureLayout[] rasters)
    {
        float rasterFactor = factor;
        foreach (int i in group)
        {
            ThemePicture picture = theme.Pictures[i];
            ThemePictureLayout layout = layouts[i] = ThemePictureLayout.Create(picture, factor);
            if (layout.X.Pixels + 2 > maxSide || layout.Y.Pixels + 2 > maxSide)
                rasterFactor = Math.Min(rasterFactor, picture.Density);
        }
        foreach (int i in group)
            rasters[i] = rasterFactor == factor ? layouts[i] : ThemePictureLayout.Create(theme.Pictures[i], rasterFactor, raster: true);
    }

    private static IEnumerable<Card[]> Cards(Theme theme, List<int>[] groups, ThemePictureLayout[] layouts) =>
        groups
            .Select(group => group.SelectMany(picture => Enumerable.Range(0, theme.Pictures[picture].Frames.Count)
                .Select(frame => new Card(picture, frame, new(0, 0, layouts[picture].X.Pixels + 2, layouts[picture].Y.Pixels + 2))))
                .OrderByDescending(card => Math.Max(card.Rect.Width, card.Rect.Height))
                .ThenByDescending(card => card.Rect.Width * card.Rect.Height).ToArray())
            .OrderByDescending(group => group.Sum(static card => (long)card.Rect.Width * card.Rect.Height));

    private static ImageRgba Decode(ThemePicture picture)
    {
        byte[] encoded = picture.File.ReadAll();
        if (!PngHeader.TryRead(encoded, out uint width, out uint height))
            throw picture.File.Refused(ThemeRefusal.PictureDecode, "the file is no longer a PNG.");
        if (width != picture.PixelWidth || height != picture.PixelHeight)
            throw ChangedSides(picture.File);
        ImageRgba decoded;
        try
        {
            decoded = ImageRgba.DecodeBounded(encoded, DecodePeak, picture.PixelWidth * picture.PixelHeight);
        }
        catch (ImageDecodeRefusal error)
        {
            throw picture.File.Refused(ThemeRefusal.PictureDecode, "the PNG could not be decoded.", error);
        }
        if (decoded.Width != picture.PixelWidth || decoded.Height != picture.PixelHeight)
            throw ChangedSides(picture.File);
        return decoded;
    }

    private static ThemeRefusedException ChangedSides(ThemeFile file) =>
        file.Refused(ThemeRefusal.PictureDimensionsChanged, "the PNG sides differ from the admitted header.");

    private static ThemeRefusedException CannotFit(ThemeFile file) =>
        file.Refused(ThemeRefusal.PictureAtlasCapacity, "the picture and its mix group must fit within the atlas limits.");
}
