using System;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Imaging;
using Xunit;

namespace KhaozEngine.Tests.Gui;

public sealed class ThemeAtlasRecordTests : RecordTest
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
        Assert.InRange(size, 1, 1_200_000);
    }

    private static string Record(Theme theme, float[] scales)
    {
        var cases = new System.Collections.Generic.SortedDictionary<float, string>();
        foreach (float scale in scales) cases.Add(scale, RecordScale(theme, scale));
        var advanced = new StringBuilder();
        RecordPacking(advanced);
        return "theme-atlas-record-v1\n" + string.Concat(cases.Values) + advanced;
    }

    private static string RecordScale(Theme theme, float scale)
    {
        var output = new StringBuilder();
        output.Append("case=scale/").Append(RecordBits.Float(scale)).Append('\n');
        WriteAtlas(output, ThemeAtlasData.Build(theme, scale), crop: true);
        return output.ToString();
    }

    private static void RecordPacking(StringBuilder output)
    {
        using var fixture = new ThemeFixture();
        fixture.WriteSmall(ThemeFixture.Main, json =>
        {
            ThemeFixture.Set(json, "pictures/a", """{"file":"a.png","density":1}""");
            ThemeFixture.Set(json, "pictures/b", """{"file":"b.png","density":1}""");
        });
        byte[] png = PngWriter.Encode(new byte[26 * 26 * 4], 26, 26);
        fixture.WriteFile("a.png", png);
        fixture.WriteFile("b.png", png);
        Theme theme = fixture.Read();
        foreach (var (name, scale, side) in new[]
        {
            ("another-page", 1f, 32),
            ("grow", 1.5f, 64),
            ("above-density", 3f, 64),
        })
        {
            output.Append("case=").Append(name).Append('\n');
            WriteAtlas(output, ThemeAtlasData.Build(theme, scale, side), crop: false);
        }

        RecordRefusal(output, "capacity", () => ThemeAtlasData.Build(theme, 1, 16));
        fixture.WriteFile("a.png", "not a PNG"u8);
        RecordRefusal(output, "not-png", () => ThemeAtlasData.Build(theme, 1));
        fixture.WriteFile("a.png", ThemeFixture.PngStart(26, 26));
        RecordRefusal(output, "decode", () => ThemeAtlasData.Build(theme, 1));
        fixture.WriteFile("a.png", PngWriter.Encode(new byte[4], 1, 1));
        RecordRefusal(output, "changed-dimensions", () => ThemeAtlasData.Build(theme, 1));
    }

    private static void RecordRefusal(StringBuilder output, string name, Action draw)
    {
        output.Append("case=").Append(name).Append('\n');
        ThemeReaderRecordTests.WriteRefusal(output, Assert.Throws<ThemeRefusedException>(draw));
    }

    internal static void WriteAtlas(StringBuilder output, ThemeAtlasData atlas, bool crop)
    {
        for (int page = 0; page < atlas.Pages.Length; page++)
        {
            ThemeAtlasPixels pixels = atlas.Pages[page];
            ThemeTableRecord.Line(output, "page", Convert.ToString(page, System.Globalization.CultureInfo.InvariantCulture)!,
                new { pixels.Width, pixels.Height, sha256 = Convert.ToHexString(SHA256.HashData(pixels.Pixels)) });
        }
        foreach (ThemeAtlasImage image in atlas.Images.OrderBy(value => value.Picture.Name, StringComparer.Ordinal))
            WriteImage(output, atlas.Pages[image.Page], image, crop && image.Picture.Name is "flare" or "iron" or "tile");
    }

    private static void WriteImage(StringBuilder output, ThemeAtlasPixels page, ThemeAtlasImage image, bool crop)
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
            rgba = crop ? Crop(page, rectangles[0]) : null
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
