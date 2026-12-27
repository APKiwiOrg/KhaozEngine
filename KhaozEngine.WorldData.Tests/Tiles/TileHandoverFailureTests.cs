using System;
using System.Linq;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.WorldData;

public sealed class TileHandoverFailureTests
{
    [NativeTheory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void RowAllocationRefusalMarksOnlyTheListsAndRegionsAlreadyReady(int failedList)
    {
        var (doc, regions) = MakeWorld();
        var writer = new TileRowWriter();
        ulong at = doc.Now;

        TileNativeBlock.FailCreationAfterForTests(failedList);
        try { Assert.Throws<OutOfMemoryException>(() => doc.Collect(null, null, writer)); }
        finally { TileNativeBlock.FailNextCreationForTests(false); }

        Assert.Equal(at, doc.Now);
        for (int i = 0; i < regions.Length; i++)
        {
            Assert.Equal(i * 2 < failedList, regions[i].ObjectRows.IsMarked);
            Assert.Equal(i * 2 + 1 < failedList, regions[i].MarkerRows.IsMarked);
        }
        var ready = regions.Select(r => (r.ObjectRows.Token, r.MarkerRows.Token)).ToArray();
        var handover = doc.Collect(null, null, writer);
        Assert.Equal(at, handover.At);
        Assert.Equal(regions, handover.Loaded.Select(row => row.Region));
        for (int i = 0; i < regions.Length; i++)
        {
            if (ready[i].Item1 != 0) Assert.Equal(ready[i].Item1, handover.Loaded[i].Objects!.Token);
            if (ready[i].Item2 != 0) Assert.Equal(ready[i].Item2, handover.Loaded[i].Markers!.Token);
        }

        (doc, regions) = MakeWorld();
        TileNativeBlock.FailCreationAfterForTests(failedList);
        try { Assert.Throws<OutOfMemoryException>(() => doc.Collect(null, null, writer)); }
        finally { TileNativeBlock.FailNextCreationForTests(false); }

        for (int i = 0; i < regions.Length; i++)
        {
            ulong before = regions[i].ChangedAt;
            regions[i].Planes[0].Underlay![0] = 12;
            Assert.Equal(i * 2 + 1 < failedList, regions[i].ChangedAt > before);
        }
    }

    [NativeTheory]
    [InlineData("Loaded")]
    [InlineData("Layers")]
    [InlineData("Departed")]
    [InlineData("Result")]
    public void StorageRefusalLeavesNoNewMarksAndTheSameCollectionCanRetry(string storage)
    {
        var (doc, regions) = MakeWorld();
        doc.UnloadedRegionHashes.Add(new RegionCoord(3, 5), "hash");
        var writer = new TileRowWriter();
        ulong at = doc.Now;
        var failed = Enum.Parse<TileHandover.Storage>(storage);

        TileHandover.BeforeAllocationForTests = step =>
        {
            if (step == failed) throw new OutOfMemoryException();
        };
        try { Assert.Throws<OutOfMemoryException>(() => doc.Collect(null, null, writer)); }
        finally { TileHandover.BeforeAllocationForTests = null; }

        Assert.Equal(at, doc.Now);
        foreach (var region in regions)
        {
            Assert.False(region.ObjectRows.IsMarked);
            Assert.False(region.MarkerRows.IsMarked);
            region.Planes[0].Underlay![0] = 12;
        }
        Assert.Equal(at, doc.Now);

        var retry = doc.Collect(null, null, writer);
        Assert.Equal(at, retry.At);
        Assert.Equal(regions, retry.Loaded.Select(row => row.Region));
        Assert.Equal("hash", Assert.Single(retry.Departed).Value.FileHash);
    }

    [Fact]
    public void HandoverTimeIsCapturedBeforeStorageIsRequested()
    {
        var document = new TileWorldDocument();
        ulong at = document.Now;
        TileHandover.BeforeAllocationForTests = step =>
        {
            if (step == TileHandover.Storage.Result) document.DisplayName = "after capture";
        };
        try
        {
            var collected = document.Collect(null, null, new TileRowWriter());
            Assert.True(document.Now > at);
            Assert.Equal(at, collected.At);
        }
        finally { TileHandover.BeforeAllocationForTests = null; }
    }

    private static (TileWorldDocument, TileRegion[]) MakeWorld()
    {
        var doc = new TileWorldDocument { PlaneCount = 1 };
        TileRegion[] regions = [doc.GetOrCreateRegion(default), doc.GetOrCreateRegion(new(0, 1))];
        foreach (TileRegion region in regions)
        {
            region.Objects.Add(new TileObject());
            region.Markers.Add(new TileMarker());
            region.Planes[0].Underlay = new TileLayer<ushort>(TileRegion.TileCount);
            region.Dirty = false;
        }
        return (doc, regions);
    }
}
