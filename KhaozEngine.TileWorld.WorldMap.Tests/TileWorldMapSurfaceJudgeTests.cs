using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using KhaozEngine.Primitives;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.WorldMap;
using KhaozEngine.WorldMap;
using Xunit;

namespace KhaozEngine.Tests.TileWorld.WorldMap;

[Trait("Category", "Native")]
public sealed class TileWorldMapSurfaceJudgeTests
{
    [Theory]
    [InlineData(1, -3, 198)]
    [InlineData(3, -3, 66)]
    [InlineData(64, -64, 5)]
    public void SurfaceCellsKeepFrozenGroundAndWater(int stride, int origin, int width)
    {
        TileWorldDocument doc = WorldWithUnloadedRegion();
        doc.GetOrCreateRegion(new(-1, 0));
        doc.GetOrCreateRegion(default);
        doc.GetOrCreateRegion(new(3, 0));
        doc.SetUnderlay(-1, 0, 0, 4);
        doc.SetUnderlay(0, 0, 0, 4);
        doc.SetCornerHeightCm(-1, 0, 0, 100);
        doc.SetCornerHeightCm(1, 1, 0, 300);
        doc.SetOverlay(-1, 0, 0, 2);
        doc.SetOverlay(1, 0, 0, 2);
        doc.SetUnderlay(-2, 1, 0, 1);
        doc.SetUnderlay(1, 1, 0, 1);
        doc.SetOverlay(1, 1, 0, 4);
        doc.SetUnderlay(-32, 32, 0, 1);
        doc.SetUnderlay(32, 32, 0, 1);
        doc.SetUnderlay(224, 32, 0, 1);

        var source = new TileWorldMapSource(doc, TileWorldMapSourceTests.Catalogs(), 0,
            new Dictionary<ushort, Color> { [2] = Color.FromHex("#123456") });
        WorldMapSurfaceGrid grid = source.SampleSurface(new(-3, 0, 198, 1), stride);
        Assert.Equal(new Vector2(origin, 0), grid.Origin);
        Assert.Equal((float)stride, grid.CellSize);
        Assert.Equal(width, grid.Width);
        Assert.Equal(1, grid.Height);

        var ground = Color.FromHex("#4d8a3a");
        var water = Color.FromHex("#2a5a9a");
        var dry = float.NaN;
        Dictionary<int, (Color Ground, float Height, float Water)> expected = stride switch
        {
            1 => new() { [2] = (Color.FromHex("#123456"), 0.25f, 0.98f), [3] = (water, 0.75f, 2.98f) },
            3 => new() { [0] = (ground, 0f, dry), [1] = (water, 0.75f, dry) },
            _ => new() { [0] = (ground, 0f, dry), [1] = (ground, 0f, dry), [4] = (ground, 0f, dry) },
        };
        for (int column = 0; column < width; column++)
        {
            var (colour, height, waterHeight) = expected.GetValueOrDefault(column, (Color.Transparent, dry, dry));
            Assert.Equal(colour, grid.Ground[column]);
            Assert.Equal(BitConverter.SingleToInt32Bits(height), BitConverter.SingleToInt32Bits(grid.SurfaceHeight[column]));
            Assert.Equal(BitConverter.SingleToInt32Bits(waterHeight), BitConverter.SingleToInt32Bits(grid.WaterSurface[column]));
        }
    }

    private static TileWorldDocument WorldWithUnloadedRegion()
    {
        var directory = Directory.CreateTempSubdirectory("tile-map-judge");
        try
        {
            var saved = new TileWorldDocument { Id = "w", PlaneCount = 1 };
            var missing = new RegionCoord(1, 0);
            saved.GetOrCreateRegion(missing);
            TileWorldFile.Save(saved, directory.FullName);
            TileWorldSource source = TileWorldSource.Open(directory.FullName);
            Assert.Contains(missing, source.KnownRegions);
            Assert.Null(source.Document.GetRegion(missing));
            return source.Document;
        }
        finally { directory.Delete(recursive: true); }
    }
}
