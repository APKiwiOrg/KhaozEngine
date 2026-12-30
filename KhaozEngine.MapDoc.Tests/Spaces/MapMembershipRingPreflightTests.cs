using System;
using System.Linq;
using System.Threading;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;
using KhaozEngine.Tests.MapDoc.Water;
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

    [Theory]
    [InlineData("CommonGrid", false)]
    [InlineData("CommonGrid", true)]
    [InlineData("PerVertex", false)]
    [InlineData("PerVertex", true)]
    [InlineData("PerVertex256", false)]
    [InlineData("PerVertex256", true)]
    [InlineData("Wide", false)]
    [InlineData("Wide", true)]
    [Trait("Issue", "2417")]
    public void RingPreflightPreservesCrossingsAfterTheFirstEdge(string representation, bool crosses)
    {
        var domain = WaterFixtures.RingWithLateCrossing(representation, crosses);
        Assert.Equal(crosses ? MapSceneStatus.Invalid : MapSceneStatus.CompleteForScope,
            MapMembershipRingPreflight.Check(domain, null, 0, domain.Rings[0].Vertices.Count));
    }

    [Fact]
    public void RingAtThePairLimitCanBeCheckedOnASmallStack()
    {
        const int side = 1024;
        var corners = new MapLatticeAddress[4 * side];
        for (int i = 0; i < side; i++)
        {
            corners[i] = MapLatticeAddress.Corner(i, 0);
            corners[side + i] = MapLatticeAddress.Corner(side, i);
            corners[2 * side + i] = MapLatticeAddress.Corner(side - i, side);
            corners[3 * side + i] = MapLatticeAddress.Corner(0, side - i);
        }
        var domain = new MapWaterDomainDoc(MapLatticeFrame.ImportedMetreCentimetre, [], [new(corners)]);
        MapSceneStatus? status = null;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { status = MapMembershipRingPreflight.Check(domain, null, 0, corners.Length); }
            catch (Exception error) { failure = error; }
        }, 256 * 1024);
        thread.Start();
        thread.Join();
        Assert.Null(failure);
        Assert.Equal(MapSceneStatus.CompleteForScope, status);
    }
}
