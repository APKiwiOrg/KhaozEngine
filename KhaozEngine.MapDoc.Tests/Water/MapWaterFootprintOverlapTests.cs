using System.Linq;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapWaterFootprintOverlapTests
{
    static MapWaterDomain Compile(params MapWaterRect[] rects) => MapWaterDomain.Compile(new(
        new(new(1, 1), new(1, 100), MapRowDirection.PositiveZ, MapHeightDatum.WorldY0), rects, []));

    [Theory]
    [InlineData(64)]
    [InlineData(128)]
    public void FootprintQueriesSweepOnlyNearPieces(int size)
    {
        var domain = Compile(Enumerable.Range(0, size).Select(i => new MapWaterRect(2 * i, 0, 2 * i + 1, 1)).ToArray());
        using var search = new MapWaterFootprintOverlap(domain);
        var work = new MapWaterWorkBudget();
        long before = MapWaterDomain.ThreadOverlapSweepRows;
        for (int i = 0; i < size; i++)
        {
            Assert.False(search.Meets(Compile(new MapWaterRect(2 * i + 1, 0, 2 * i + 2, 1)), work));
            Assert.True(search.Meets(Compile(new MapWaterRect(2 * i, 0, 2 * i + 1, 1)), work));
        }
        Assert.InRange(MapWaterDomain.ThreadOverlapSweepRows - before, 1, 4L * size);
        Assert.InRange(work.Charged, 1, 64L * size);
    }
}
