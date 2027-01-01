using System;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using KhaozEngine.Gui.Styles;
using Xunit;

namespace KhaozEngine.Tests.Gui;

public sealed class ThemeAtlasRecordTests
{
    [Fact]
    public void The_atlas_matches_the_packed_rectangles_and_pixels()
    {
        using var fixture = new CanvasRecordFixture();
        var theme = fixture.Theme.Read();
        float[] scales = [1f, 1.25f, 4f / 3, 1.5f, 2f];
        string first = Record(theme, scales);
        string second = Record(theme, scales.Reverse().ToArray());
        string? reordered = RecordGolden.Difference("Atlas reordered", first, second);
        Assert.True(reordered is null, reordered);
        string? difference = RecordGolden.Check("Atlas", first);
        Assert.True(difference is null, difference);
    }

    [Fact]
    public void The_complete_record_stays_within_the_fixture_budget()
    {
        var assembly = typeof(ThemeAtlasRecordTests).Assembly;
        long size = 0;
        foreach (string name in assembly.GetManifestResourceNames().Where(name => name.StartsWith(CanvasRecordFixture.ResourceRoot, StringComparison.Ordinal)))
        {
            using var data = assembly.GetManifestResourceStream(name)!;
            size += data.Length;
        }
        Assert.InRange(size, 1, 400_000);
    }

    private static string Record(Theme theme, float[] scales)
    {
        var cases = new System.Collections.Generic.SortedDictionary<float, string>();
        foreach (float scale in scales)
        {
            var output = new StringBuilder();
            output.Append("case=scale/").Append(RecordBits.Float(scale)).Append('\n');
            ThemeAtlasData atlas = ThemeAtlasData.Build(theme, scale);
            Assert.Equal(new[] { "flare", "iron", "tile" },
                atlas.Images.Select(image => image.Picture.Name).Order(StringComparer.Ordinal));
            for (int page = 0; page < atlas.Pages.Length; page++)
            {
                ThemeAtlasPixels pixels = atlas.Pages[page];
                ThemeTableRecord.Line(output, "page", Convert.ToString(page, System.Globalization.CultureInfo.InvariantCulture)!,
                    new { pixels.Width, pixels.Height, sha256 = Convert.ToHexString(SHA256.HashData(pixels.Pixels)) });
            }
            foreach (ThemeAtlasImage image in atlas.Images.OrderBy(value => value.Picture.Name, StringComparer.Ordinal))
                WriteImage(output, atlas.Pages[image.Page], image);
            cases.Add(scale, output.ToString());
        }
        return "theme-atlas-record-v1\n" + string.Concat(cases.Values);
    }

    private static void WriteImage(StringBuilder output, ThemeAtlasPixels page, ThemeAtlasImage image)
    {
        int[][] rectangles = image.Frames.Select(uv => new[]
        {
            Pixel(uv.X, page.Width), Pixel(uv.Y, page.Height),
            Pixel(uv.Z, page.Width), Pixel(uv.W, page.Height)
        }).ToArray();
        ThemeTableRecord.Line(output, "image", image.Picture.Name, new
        {
            image.Page, rectangles, margins = RecordBits.Four(image.Layout.Margins), cuts = RecordBits.Four(image.Layout.Cuts),
            layout = Layout(image.Layout), raster = image.Raster is { } raster ? Layout(raster) : null,
            tone = RecordBits.Four(image.Tone),
            rgba = Crop(page, rectangles[0])
        });
    }

    private static object Layout(ThemePictureLayout image) => new
    {
        image.X, image.Y, image.RepeatX, image.RepeatY,
        margins = RecordBits.Four(image.Margins), cuts = RecordBits.Four(image.Cuts),
        period = new[] { RecordBits.Float(image.Period.X), RecordBits.Float(image.Period.Y) }
    };

    private static int Pixel(float value, int extent) => (int)MathF.Round(value * extent);

    private static string Crop(ThemeAtlasPixels page, int[] rectangle)
    {
        var bytes = new byte[rectangle[2] * rectangle[3] * 4];
        int width = rectangle[2] * 4;
        for (int row = 0; row < rectangle[3]; row++)
        {
            int offset = ((rectangle[1] + row) * page.Width + rectangle[0]) * 4;
            page.Pixels.AsSpan(offset, width).CopyTo(bytes.AsSpan(row * width, width));
        }
        return Convert.ToHexString(bytes);
    }
}
