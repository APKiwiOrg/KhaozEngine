using System.Linq;
using System;
using System.IO;
using System.Numerics;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Imaging;
using Xunit;
using static KhaozEngine.Tests.Gui.ThemeFixture;

namespace KhaozEngine.Tests.Gui;

[Trait("Category", "Native")]
public sealed class ThemeAtlasTests
{
    [Fact]
    public void An_orthogonal_strip_does_not_grow_a_sparse_page()
    {
        var first = new ThemeAtlasPage(8192);
        var fresh = new ThemeAtlasPage(8192);
        Span<ThemeAtlasRect> placed = stackalloc ThemeAtlasRect[1];
        Assert.True(first.TryPlace([new(0, 0, 4094, 4)], placed, grow: true));
        Assert.True(fresh.TryPlace([new(0, 0, 4, 4094)], placed, grow: true));
        Assert.False(first.TryPlace([new(0, 0, 4, 4094)], placed, grow: true, fresh.Width * fresh.Height));
        Assert.Equal((4094, 4), (first.Width, first.Height));
    }

    [Fact]
    public void Shrinking_uses_every_texel_and_averages_premultiplied_rgba()
    {
        using var fixture = new ThemeFixture();
        byte[] pixels = [255, 0, 0, 255, 0, 255, 0, 0, 0, 0, 255, 128];
        fixture.WriteSmall(Main, json => Set(json, "pictures/swatch", """{"file":"test.png","density":3}"""));
        fixture.WriteFile("test.png", PngWriter.Encode(pixels, 3, 1));

        ThemeAtlasData atlas = ThemeAtlasData.Build(fixture.Read(), 1);
        ThemeAtlasPixels page = Assert.Single(atlas.Pages);
        Assert.Equal((3, 3), (page.Width, page.Height));
        byte[] expected = [85, 0, 43, 128];
        Assert.Equal(expected, page.Pixels[16..20]);
        Assert.Equal(expected, page.Pixels[..4]);
        Assert.Equal(expected, page.Pixels[^4..]);
    }

    [Fact]
    public void A_picture_that_would_overflow_when_enlarged_keeps_its_file_raster()
    {
        using var fixture = new ThemeFixture();
        fixture.WriteSmall(Main, json => Set(json, "pictures/a", """{"file":"test.png","density":1}"""));
        fixture.WriteFile("test.png", PngWriter.Encode(new byte[4 * 8 * 3], 8, 3));

        ThemeAtlasData atlas = ThemeAtlasData.Build(fixture.Read(), 2, maxSide: 16);
        ThemeAtlasImage image = Assert.Single(atlas.Images);
        ThemeAtlasPixels page = Assert.Single(atlas.Pages);
        Assert.Equal(16, image.Layout.X.Pixels);
        Assert.Equal(6, image.Layout.Y.Pixels);
        Assert.Equal((10, 5), (page.Width, page.Height));
    }

    [Fact]
    public void A_small_group_does_not_pack_against_an_empty_maximum_side()
    {
        using var fixture = new ThemeFixture();
        fixture.WriteSmall(Main, json =>
        {
            Set(json, "pictures/a", """{"file":"wide.png","density":1}""");
            Set(json, "pictures/b", """{"file":"tall.png","density":1}""");
            Set(json, "pictures/c", """{"file":"tall.png","density":1}""");
            Set(json, "pictures/d", """{"file":"wide.png","density":1}""");
        });
        fixture.WriteFile("wide.png", PngWriter.Encode(new byte[4 * 28 * 6], 28, 6));
        fixture.WriteFile("tall.png", PngWriter.Encode(new byte[4 * 6 * 28], 6, 28));
        ThemeAtlasData atlas = ThemeAtlasData.Build(fixture.Read(), 1);
        Assert.Equal(4, atlas.Images.Length);
        Assert.InRange(atlas.Pages.Sum(page => page.Width * page.Height), 4 * 30 * 8, 32 * 64);
    }

    [Theory]
    [InlineData(0, false, 0)]
    [InlineData(100, false, 1)]
    [InlineData(1000, false, 2)]
    [InlineData(100, true, 0)]
    public void Animation_uses_one_frame_from_the_clock_or_holds_the_first(double clock, bool steady, int expected)
    {
        using var fixture = new ThemeFixture();
        fixture.WriteSmall(Main, json => Set(json, "pictures/swatch", """{"file":"test.png","density":1,"frames":{"count":4,"columns":4,"per.second":10}}"""));
        fixture.WriteFile("test.png", PngWriter.Encode([255, 0, 0, 255, 0, 255, 0, 255, 0, 0, 255, 255, 255, 255, 255, 255], 4, 1));

        ThemeAtlasData atlas = ThemeAtlasData.Build(fixture.Read(), 1);
        ThemeAtlasImage image = Assert.Single(atlas.Images);
        Vector4 uv = image.Frame(clock, steady);
        ThemeAtlasPixels page = atlas.Pages[image.Page];
        int at = ((int)MathF.Round(uv.Y * page.Height) * page.Width + (int)MathF.Round(uv.X * page.Width)) * 4;
        Assert.Equal(255, page.Pixels[at + expected]);
        Assert.Equal(255, page.Pixels[at] + page.Pixels[at + 1] + page.Pixels[at + 2]);
    }

    [Theory]
    [InlineData(false, 5)]
    [InlineData(true, 8)]
    public void A_picture_mix_requires_one_page_even_when_the_pictures_each_fit(bool mix, int maxSide)
    {
        using var fixture = new ThemeFixture();
        fixture.WriteSmall(Main, json =>
        {
            Set(json, "pictures/a", """{"file":"a.png","density":1}""");
            Set(json, "pictures/b", """{"file":"b.png","density":1}""");
            Set(json, "styles/box/rest/picture", "\"a\"");
            if (mix) Set(json, "styles/box/hover/picture", "\"b\"");
        });
        byte[] png = PngWriter.Encode(new byte[16], 2, 2);
        fixture.WriteFile("a.png", png);
        fixture.WriteFile("b.png", png);
        Theme theme = fixture.Read();

        ThemeAtlasData atlas = ThemeAtlasData.Build(theme, 1, maxSide);
        Assert.Equal(mix ? 1 : 2, atlas.Pages.Length);
        if (!mix) return;
        ThemeRefusedException refused = Assert.Throws<ThemeRefusedException>(() => ThemeAtlasData.Build(theme, 1, 5));
        Assert.Equal(ThemeRefusal.PictureAtlasCapacity, refused.Reason);
        Assert.Contains(refused.File, new[] { "a.png", "b.png" });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_asset_changed_since_admission_names_its_png(bool changedSize)
    {
        using var fixture = new ThemeFixture();
        fixture.WriteSmall(Main, json => Set(json, "pictures/swatch", """{"file":"test.png","density":1}"""));
        fixture.WriteFile("test.png", PngWriter.Encode(new byte[4], 1, 1));
        Theme theme = fixture.Read();
        fixture.WriteFile("test.png", changedSize ? PngWriter.Encode(new byte[8], 2, 1) : PngStart(1, 1));

        ThemeRefusedException refusal = Assert.Throws<ThemeRefusedException>(() => ThemeAtlasData.Build(theme, 1));
        Assert.Equal((changedSize ? ThemeRefusal.PictureDimensionsChanged : ThemeRefusal.PictureDecode, "test.png"),
            (refusal.Reason, refusal.File));
    }

    [Theory]
    [InlineData("theme.json")]
    [InlineData("test.png")]
    [InlineData("plain.ttf")]
    public void A_theme_edit_invalidates_the_stamp_of_the_changed_file(string file)
    {
        using var fixture = new ThemeFixture();
        fixture.WriteSmall(Main, json => Set(json, "pictures/swatch", """{"file":"test.png","density":1}"""));
        fixture.WriteFile("test.png", PngWriter.Encode(new byte[4], 1, 1));
        fixture.WriteRenderableFont();
        using PreparedTheme prepared = PreparedTheme.Read(fixture.Library, Main, 1, notices: false);
        ThemeFileStamp stamp = Assert.Single(prepared.Stamps, entry => entry.File.RelativePath == file);
        Assert.True(stamp.IsCurrent());
        string path = Path.Combine(fixture.Folder(), file);
        File.SetLastWriteTimeUtc(path, stamp.LastWrite.AddSeconds(-5));
        Assert.False(stamp.IsCurrent());
    }
}
