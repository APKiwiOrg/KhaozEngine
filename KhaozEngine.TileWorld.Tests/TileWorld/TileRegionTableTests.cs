using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

public sealed class TileRegionTableTests
{
    [Fact]
    public void ASeededWalkKeepsTheSameRegionsAndArrivalOrderAsAList()
    {
        var table = new TileRegionTable();
        var model = new List<TileRegion>();
        var random = new Random(2209);
        RegionCoord[] keys =
            [.. Enumerable.Range(-12, 25).SelectMany(x => Enumerable.Range(-2, 5).Select(z => new RegionCoord(x, z)))];

        foreach (var key in keys.Take(20)) Add(key);
        Assert.Equal(20, table.Count);
        foreach (var key in keys.Take(20).Where((_, index) => index % 2 == 0)) Remove(key);
        foreach (var key in keys.Take(20).Where((_, index) => index % 2 == 0)) Add(key);
        for (int step = 0; step < 240; step++)
        {
            RegionCoord key = keys[random.Next(keys.Length)];
            var expected = model.FirstOrDefault(region => region.Coord == key);
            Assert.Same(expected, table.Find(key));
            if (random.Next(2) == 0)
            {
                if (expected is null) Add(key);
                else Assert.Throws<ArgumentException>(() => table.Add(new TileRegion(key, 1)));
            }
            else if (expected is not null) Remove(key);
            else Assert.False(table.Remove(key, out _));
            Check();
        }

        void Add(RegionCoord key)
        {
            var region = new TileRegion(key, 1);
            table.Add(region);
            model.Add(region);
            Check();
        }

        void Remove(RegionCoord key)
        {
            var region = model.Single(entry => entry.Coord == key);
            Assert.True(table.Remove(key, out var removed));
            Assert.Same(region, removed);
            model.Remove(region);
            Check();
        }

        void Check()
        {
            Assert.Equal(model.Count, table.Count);
            Assert.Equal(model.Select(region => region.Coord), table.Keys);
            Assert.Equal(model, table.InOrder.AsEnumerable());
            foreach (var region in model) Assert.Same(region, table[region.Coord]);
        }
    }

    [Fact]
    public void RemovingTheCurrentAndNextRegionsLeavesRemainingItemsInTheWalk()
    {
        var table = new TileRegionTable();
        foreach (int x in new[] { -1, 0, 1, 2 }) table.Add(new TileRegion(new(x, 0), 1));
        var seen = new List<int>();

        foreach (var region in table.InOrder)
        {
            seen.Add(region.Coord.Rx);
            if (region.Coord.Rx != -1) continue;
            Assert.True(table.Remove(region.Coord, out _));
            Assert.True(table.Remove(default, out _));
        }

        Assert.Equal(new[] { -1, 1, 2 }, seen);
        Assert.Equal(new[] { new RegionCoord(1, 0), new RegionCoord(2, 0) }, table.Keys);
    }

    [Fact]
    public void AddingARegionEndsAnOpenWalk()
    {
        var table = new TileRegionTable();
        table.Add(new TileRegion(default, 1));
        var walk = table.InOrder.GetEnumerator();
        Assert.True(walk.MoveNext());

        table.Add(new TileRegion(new(1, 0), 1));

        Assert.Throws<InvalidOperationException>(() => walk.MoveNext());
    }

}

[Collection("AllocSensitive")]
public sealed class TileRegionTableAllocationTests
{
    [Fact]
    public void AConcreteRegionWalkDoesNotAllocate()
    {
        var table = new TileRegionTable();
        table.Add(new TileRegion(new(2, 0), 1));
        table.Add(new TileRegion(new(4, 0), 1));
        int sum = 0;

        AllocAssert.NoPerCallAllocation("region table", () =>
        {
            sum = 0;
            foreach (var region in table.InOrder) sum += region.Coord.Rx;
        });
        Assert.Equal(6, sum);
    }
}
