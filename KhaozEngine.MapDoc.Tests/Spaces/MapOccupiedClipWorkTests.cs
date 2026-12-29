using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;
using KhaozEngine.Tests.MapDoc;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapOccupiedClipWorkTests
{
    [Theory]
    [InlineData(32, false)]
    [InlineData(64, false)]
    [InlineData(32, true)]
    public void LongOccupiedCutChargesEachHalfPlaneBeforeClipping(int corners, bool difference)
    {
        static MapWideXz P(long x, long z) => new(MapWideRational.From(x), MapWideRational.From(z));
        var subject = Enumerable.Range(0, corners).Select(x => P(x, (long)x * x)).ToArray();
        const long extent = 8192;
        int side = corners / 4;
        long Step(int i) => 2 * extent * i / side;
        var clip = Enumerable.Range(0, 4).SelectMany(edge => Enumerable.Range(0, side).Select(i => edge switch
        {
            0 => P(-extent + Step(i), -extent),
            1 => P(extent, -extent + Step(i)),
            2 => P(extent - Step(i), extent),
            _ => P(-extent, extent - Step(i)),
        })).ToArray();
        long cost = (long)corners * (corners + 1) * (difference ? 2 : 1);

        var work = new MapOccupiedClipWork(cost);
        if (difference)
            Assert.Empty(MapOccupiedPartitions.Difference(subject, clip, work));
        else
            Assert.Equal(subject, MapOccupiedPartitions.Intersect(subject, clip, work));
        Assert.Equal(cost, work.Charged);

        var over = new MapOccupiedClipWork(cost - 1);
        var refusal = Assert.Throws<MapDocumentException>(() =>
        {
            if (difference)
                _ = MapOccupiedPartitions.Difference(subject, clip, over).ToArray();
            else
                _ = MapOccupiedPartitions.Intersect(subject, clip, over);
        });
        Assert.Equal(MapDocumentRefusal.WorkCapacityExceeded, refusal.Reason);
        Assert.Equal("MaxOccupiedClipWork", refusal.Budget);
        Assert.Equal(cost, refusal.ActualCount);
        Assert.Equal(cost - 1, refusal.Limit);
    }

    [Fact]
    public void WidePartitionReturnsTheLongRoomClipRefusal()
    {
        var set = MapOccupiedPartitionRefusalTests.Scene(1);
        var patch = set.Patches.Values.Single();
        var prism = patch.Records.OfType<MapPrismDomain>().Single();
        MapLatticeAddress[] points =
        [
            MapLatticeAddress.Corner(8, 1), MapLatticeAddress.Corner(24, 1), MapLatticeAddress.Corner(28, 3),
            MapLatticeAddress.Corner(30, 7), MapLatticeAddress.Corner(30, 25), MapLatticeAddress.Corner(28, 29),
            MapLatticeAddress.Corner(24, 31), MapLatticeAddress.Corner(8, 31), MapLatticeAddress.Corner(4, 29),
            MapLatticeAddress.Corner(2, 25), MapLatticeAddress.Corner(2, 7), MapLatticeAddress.Corner(4, 3),
        ];
        var frame = prism.Footprint.Frame with { CellUnitMetres = new(1, 32) };
        patch.Records[patch.Records.IndexOf(prism)] = prism with { Footprint = new(frame, [], [new(points)]) };
        var view = MapOccupiedPartitionRefusalTests.View(set);
        var min = new MapExactXz(new(0, 1), new(0, 1));
        var max = new MapExactXz(new(1, 1), new(1, 1));

        var result = MapOccupiedPartitions.BuildWide(view, min, max, new(), false, clips: new(0));

        Assert.Empty(result.Pieces);
        Assert.Equal(MapRefinementStatus.CapacityExceeded, result.Status);
        var finding = Assert.IsType<MapDocumentFinding>(result.Finding);
        Assert.Equal(MapDocumentRefusal.WorkCapacityExceeded, finding.Reason);
        Assert.Equal("MaxOccupiedClipWork", finding.Budget);
        Assert.Equal(4, finding.ActualCount);
        Assert.Equal(0, finding.Limit);
        Assert.Equal(MapRefinementStatus.Complete, MapOccupiedPartitions.BuildWide(view, min, max, new(), false).Status);
    }
}
