using System.Linq;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapMembershipRingPreflightTests
{
    [Theory]
    [InlineData(1, false, MapSceneStatus.CompleteForScope)]
    [InlineData(0, false, MapSceneStatus.Invalid)]
    [InlineData(0, true, MapSceneStatus.Invalid)]
    [InlineData(1, true, MapSceneStatus.NotRepresentable)]
    public void RingPreflightKeepsCornerAndContactOrder(int turnZ, bool unrepresentable, MapSceneStatus expected)
    {
        (long X, long Z)[] corners = [(0, 0), (3, 0), (3, 3), (1, turnZ), (0, 3)];
        if (unrepresentable) corners[4] = (long.MaxValue, 3);
        var ring = new MapWaterRing(corners.Select(corner => MapLatticeAddress.Corner(corner.X, corner.Z)).ToArray());
        var domain = new MapWaterDomainDoc(new(new(2, 1), new(1, 100), MapRowDirection.PositiveZ, MapHeightDatum.WorldY0),
            [], [ring]);
        Assert.Equal(expected, MapMembershipRingPreflight.Check(domain, null, 0, corners.Length));
    }
}
