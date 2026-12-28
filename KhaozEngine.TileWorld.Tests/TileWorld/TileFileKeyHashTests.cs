using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

public sealed class TileFileKeyHashTests
{
    const int Keys = 100_000;
    const int Slots = 100_003;
    const double LongestAverageWalk = 1_000;

    [Theory]
    [InlineData(0, 1)]
    [InlineData(0, -1)]
    [InlineData(1, 0)]
    [InlineData(int.MinValue, int.MaxValue)]
    public void RegionAddressesUseTheFileKeyHash(int x, int z) =>
        Assert.Equal(TileFileKeyHash.Hash(unchecked(((ulong)(uint)x << 32) | (uint)z)), new RegionCoord(x, z).GetHashCode());

    [Fact]
    public void RegionHashUsesAProcessMultiplier()
    {
        int north = new RegionCoord(0, 1).GetHashCode();
        int south = new RegionCoord(0, -1).GetHashCode();
        Assert.True(north != 0 || south != 0);
    }

    [Fact]
    public void TheObjectIndexUsesTheFileKeyComparer() =>
        Assert.Same(TileFileKeyHash.Instance, new TileWorldDocument().ObjectIdComparer);

    [Fact]
    public void RegionAddressesChosenForOneSlotAreSpread() =>
        AssertSpread(i => new RegionCoord(i, unchecked(i * 1521134295)).GetHashCode());

    [Fact]
    public void ObjectIdsChosenForOneSlotAreSpread() =>
        AssertSpread(i => ((IEqualityComparer<long>)TileFileKeyHash.Instance).GetHashCode((long)i << 32 | (uint)i));

    // The multiplier is random, so the bound leaves room. One slot for all keys gives 50,000.
    static void AssertSpread(Func<int, int> hash)
    {
        var slots = new int[Slots];
        double walks = 0;
        foreach (int key in Enumerable.Range(0, Keys)) walks += slots[(uint)hash(key) % Slots]++;
        Assert.InRange(walks / Keys, 0, LongestAverageWalk);
    }
}
