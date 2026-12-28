using System.Collections.Generic;
using KhaozEngine.TileWorld;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.TileWorld;

public sealed class TileFileKeyHashTests(ITestOutputHelper output)
{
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
    public void OrdinaryCoordinatesAndObjectIdsStayDistinct()
    {
        var document = new TileWorldDocument();
        var coordinates = new CountedEquality<RegionCoord>(EqualityComparer<RegionCoord>.Default);
        var recordCoordinates = new CountedEquality<PlainCoordinate>(EqualityComparer<PlainCoordinate>.Default);
        var ids = new CountedEquality<long>(document.ObjectIdComparer);
        var regions = new HashSet<RegionCoord>(coordinates);
        var plain = new HashSet<PlainCoordinate>(recordCoordinates);
        var objects = new HashSet<long>(ids);
        long id = 1;
        for (int z = -100; z < 100; ++z)
            for (int x = -100; x < 100; ++x)
            {
                regions.Add(new RegionCoord(x, z));
                plain.Add(new PlainCoordinate(x, z));
                objects.Add(id++);
            }
        Assert.Equal(40_000, regions.Count);
        Assert.Equal(regions.Count, plain.Count);
        Assert.Equal(40_000, objects.Count);
        output.WriteLine($"Ordinary inserts, {regions.Count} per table. Region comparisons {coordinates.Comparisons}, default record comparisons {recordCoordinates.Comparisons}, object ID comparisons {ids.Comparisons}.");
    }

    private readonly record struct PlainCoordinate(int X, int Z);

    private sealed class CountedEquality<T>(IEqualityComparer<T> inner) : IEqualityComparer<T> where T : struct
    {
        public int Comparisons { get; private set; }

        public bool Equals(T left, T right)
        {
            ++Comparisons;
            return inner.Equals(left, right);
        }

        public int GetHashCode(T value) => inner.GetHashCode(value);
    }
}
