using System.Collections.ObjectModel;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.WorldData;

[Collection("AllocSensitive")]
public sealed class TileHandoverAllocationTests
{
    [NativeFact]
    public void WarmLendingAllocatesOnlyTheBlockAndItsHolder()
    {
        var region = new TileRegion(default, 1);
        var item = new TileObject { ArchetypeId = "tree", Tags = ["tall"] };
        region.Objects.Add(item);
        var writer = new TileRowWriter();
        TileNativeBlock? warm = null, changed = null, unchanged = null, copy = null;

        long[] bytes = AllocationMeasurement.Measure("lending a list", () =>
        {
            warm = region.ObjectRows.Lend(writer)!;
            copy = warm.Copy();
            item.ArchetypeId = "reed";
        }, [() => changed = region.ObjectRows.Lend(writer), () => unchanged = region.ObjectRows.Lend(writer), () => copy = changed!.Copy()]);

        Assert.Equal(bytes[2], bytes[0]);
        Assert.Equal(0, bytes[1]);
        Assert.NotEqual(warm!.Token, changed!.Token);
        Assert.Same(changed, unchanged);
        Assert.NotNull(copy);
    }

    [Fact]
    public void ACollectionWithoutAChangeAllocatesOnlyItsResult()
    {
        var doc = new TileWorldDocument();
        doc.GetOrCreateRegion(default);
        doc.UnloadedRegionHashes.Add(new(3, 0), "known");
        var writer = new TileRowWriter();
        var baseline = new TileVersion(doc.Collect(null, null, writer).At);
        var empty = ReadOnlyDictionary<RegionCoord, TileDeparture>.Empty;
        TileHandover? unchanged = null, result = null;

        long[] bytes = AllocationMeasurement.Measure("a collection without a change", () =>
        {
            unchanged = doc.Collect(baseline, baseline, writer);
            result = new TileHandover { Departed = empty };
        }, [() => unchanged = doc.Collect(baseline, baseline, writer), () => result = new TileHandover { Departed = empty }]);

        Assert.Equal(bytes[1], bytes[0]);
        Assert.Same(baseline, unchanged!.Base);
        Assert.Equal((baseline.At, 0), (unchanged.At, unchanged.Parts));
        Assert.Empty(unchanged.Loaded);
        Assert.Empty(unchanged.Departed);
        Assert.NotNull(result);
    }
}
