using System;
using System.Numerics;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

/// <summary>Hex parsing of the colours in a catalog, and what it refuses.</summary>
public class TileColorsTests
{
    const float Tolerance = 1e-3f;

    [Fact]
    public void Parse_reads_a_six_digit_hex_as_opaque_rgba()
    {
        Vector4 c = TileColors.Parse("#4d8a3a");
        Assert.Equal(0.302f, c.X, Tolerance);
        Assert.Equal(0.541f, c.Y, Tolerance);
        Assert.Equal(0.227f, c.Z, Tolerance);
        Assert.Equal(1f, c.W, Tolerance);
    }

    [Fact]
    public void Parse_reads_an_eight_digit_hex_alpha()
    {
        Vector4 c = TileColors.Parse("#4D8A3A80");
        Assert.Equal(0.302f, c.X, Tolerance);
        Assert.Equal(0.541f, c.Y, Tolerance);
        Assert.Equal(0.227f, c.Z, Tolerance);
        Assert.Equal(128f / 255f, c.W, Tolerance);
    }

    [Theory]
    [InlineData("04d8a3a", "#4d8a3a", TileWorldRefusal.ColourShapeInvalid, null, null)]
    [InlineData("#4d8a3", "#4d8a3a", TileWorldRefusal.ColourShapeInvalid, null, null)]
    [InlineData("#4d8a3ag0", "#4d8a3af0", TileWorldRefusal.ColourDigitInvalid, 7, 'g')]
    [InlineData("#zd8a3a", "#4d8a3a", TileWorldRefusal.ColourDigitInvalid, 1, 'z')]
    [InlineData("#4z8a3a", "#4d8a3a", TileWorldRefusal.ColourDigitInvalid, 2, 'z')]
    [InlineData("", "#4d8a3a", TileWorldRefusal.ColourShapeInvalid, null, null)]
    public void Parse_rejects_malformed_hex(string hex, string control, TileWorldRefusal reason,
                                           int? characterIndex, char? character)
    {
        var ex = Assert.Throws<TileWorldException>(() => TileColors.Parse(hex));
        Assert.Equal(reason, ex.Reason);
        Assert.Equal(hex, ex.ColourText);
        Assert.Equal(characterIndex, ex.CharacterIndex);
        Assert.Equal(character, ex.Character);

        TileColors.Parse(control);
    }

    [Fact]
    public void Parse_of_null_throws_the_same_content_error_as_any_other_bad_colour()
    {
        // A catalog material whose colour was written as JSON null is bad content, not a caller bug, so it fails
        // with the tile-world error every other malformed colour raises rather than as an argument error.
        var ex = Assert.Throws<TileWorldException>(() => TileColors.Parse((string?)null));
        Assert.Equal(TileWorldRefusal.ColourNull, ex.Reason);
        Assert.Null(ex.ColourText);

        var blank = new GroundMaterial { Id = 9, Name = "blank", Color = null! };
        var materialEx = Assert.Throws<TileWorldException>(() => TileColors.Parse(blank));
        Assert.Equal(TileWorldRefusal.ColourNull, materialEx.Reason);
        Assert.Null(materialEx.ColourText);

        Assert.Equal(Vector4.One, TileColors.Parse(new GroundMaterial { Id = 9, Name = "blank", Color = "#ffffff" }));
    }

    [Fact]
    public void Parse_of_a_material_reads_its_color()
    {
        GroundMaterial grass = TileRenderTestData.Catalogs.Material(TileRenderTestData.Grass)!;
        Assert.Equal(TileColors.Parse(grass.Color), TileColors.Parse(grass));
    }
}
