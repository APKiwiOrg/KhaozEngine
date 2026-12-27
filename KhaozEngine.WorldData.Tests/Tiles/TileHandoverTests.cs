using System;
using System.Linq;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.WorldData;

public sealed class TileHandoverTests
{
    [Fact]
    public void FullHandoverSuppliesEveryPartAndKnownHashInArrivalOrder()
    {
        var doc = new TileWorldDocument { PlaneCount = 1 };
        var region = doc.GetOrCreateRegion(default);
        doc.PlaneCount = 2;
        RegionCoord known = new(2, 0), gone = new(3, 0);
        doc.UnloadedRegionHashes.Add(known, "second position");
        doc.UnloadedRegionHashes.Add(region.Coord, "resident overlap");
        doc.UnloadedRegionHashes.Add(gone, "deleted");
        Assert.True(doc.DeleteRegion(gone));

        var handover = doc.Collect(null, null, new TileRowWriter());
        Assert.Null(handover.Base);
        Assert.Equal(doc.Now, handover.At);
        Assert.Equal(15, handover.Parts);
        var row = Assert.Single(handover.Loaded);
        Assert.Same(region, row.Region);
        Assert.True(row.Arrived);
        Assert.True(row.Edited);
        Assert.Equal(6, row.Layers.Length);
        Assert.All(row.Layers.ToArray(), block => Assert.Null(block));
        Assert.Equal(new[] { known, region.Coord }, handover.Departed.Keys);
        Assert.Equal("resident overlap", handover.Departed[region.Coord].FileHash);
    }

    [NativeFact]
    public void EmptyListsAreMarkedAndOnlyTheChangedRegionIsCollectedAfterTheirFirstWrite()
    {
        var doc = new TileWorldDocument();
        var region = doc.GetOrCreateRegion(default);
        doc.GetOrCreateRegion(new(1, 0));
        var writer = new TileRowWriter();
        var first = doc.Collect(null, null, writer);
        var baseline = new TileVersion(first.At);
        Assert.True(region.ObjectRows.IsMarked);
        Assert.True(region.MarkerRows.IsMarked);
        Assert.Equal((0UL, 0UL), (region.ObjectRows.Token, region.MarkerRows.Token));

        region.Objects.Add(new TileObject { ArchetypeId = "tree" });
        region.Markers.Add(new TileMarker { Name = "door" });
        var next = doc.Collect(baseline, baseline, writer);
        var row = Assert.Single(next.Loaded);
        Assert.Same(region, row.Region);
        Assert.False(row.Arrived);
        Assert.True(row.Edited);
        Assert.Empty(next.Departed);
        Assert.Equal(0, next.Parts);
        region.Objects.Clear();
        region.Markers.Clear();
        var removed = Assert.Single(doc.Collect(new TileVersion(next.At), baseline, writer).Loaded);
        Assert.Null(removed.Objects);
        Assert.Null(removed.Markers);
        Assert.True(region.ObjectRows.IsMarked);
        Assert.True(region.MarkerRows.IsMarked);
    }

    [NativeFact]
    public unsafe void EachLayerAndEachRowGoesAlongInItsOwnSlot()
    {
        var doc = new TileWorldDocument { PlaneCount = 2 };
        var region = doc.GetOrCreateRegion(default);
        for (int i = 0; i < 2; i++)
        {
            var plane = region.Planes[i];
            (plane.Heights = new(TileRegion.TileCount))[0] = (short)(10 * i + 1);
            (plane.Underlay = new(TileRegion.TileCount))[0] = (ushort)(10 * i + 2);
            (plane.Overlay = new(TileRegion.TileCount))[0] = (ushort)(10 * i + 3);
            (plane.OverlayShape = new(TileRegion.TileCount))[0] = (byte)(10 * i + 4);
            (plane.OverlayRotation = new(TileRegion.TileCount))[0] = (byte)(10 * i + 5);
            (plane.Settings = new(TileRegion.TileCount))[0] = (byte)(10 * i + 6);
        }
        region.Objects.AddRange([new() { Id = 1, ArchetypeId = "tree" }, new() { Id = 2, ArchetypeId = "wall", Tags = ["old"] }]);
        var writer = new TileRowWriter();
        var first = doc.Collect(null, null, writer);
        region.Objects[1].Tags![0] = "new";
        var next = doc.Collect(new TileVersion(first.At), null, writer);

        foreach (var row in new[] { Assert.Single(first.Loaded), Assert.Single(next.Loaded) })
        {
            var values = row.Layers.ToArray().Select(block => block!.Kind == TileBlockKind.Bytes ? *(byte*)block.Data : *(short*)block.Data);
            Assert.Equal([1, 2, 3, 4, 5, 6, 11, 12, 13, 14, 15, 16], values);
            Assert.Equal([1L, 2L], new[] { 0, 1 }.Select(slot => TilePackedRowReader.Object(row.Objects!, slot).Id));
        }
        Assert.Equal(["old"], TilePackedRowReader.Object(first.Loaded[0].Objects!, 1).Tags!);
        Assert.Equal(["new"], TilePackedRowReader.Object(next.Loaded[0].Objects!, 1).Tags!);
        GC.KeepAlive(first);
        GC.KeepAlive(next);
    }

    [Theory]
    [InlineData((int)TileWorldPart.Header)]
    [InlineData((int)TileWorldPart.Foliage)]
    [InlineData((int)TileWorldPart.Clearance)]
    [InlineData((int)TileWorldPart.Index)]
    public void APartGoesAlone(int part)
    {
        var doc = new TileWorldDocument();
        doc.GetOrCreateRegion(default);
        doc.UnloadedRegionHashes.Add(new(3, 0), "known");
        var writer = new TileRowWriter();
        var baseline = new TileVersion(doc.Collect(null, null, writer).At);

        doc.Touch((TileWorldPart)part);

        var change = doc.Collect(baseline, baseline, writer);
        Assert.Equal(1 << part, change.Parts);
        Assert.Empty(change.Loaded);
        Assert.Empty(change.Departed);
    }

    [NativeFact]
    public void DeparturesAndRejoinsUseArrivalOrderAndTheShownVersionForEdits()
    {
        using var files = new TileFormatParityTests.ManifestFile([]);
        var original = new TileWorldDocument { Id = "handover", PlaneCount = 1 };
        RegionCoord a = default, b = new(1, 0), c = new(2, 0);
        original.GetOrCreateRegion(a);
        original.GetOrCreateRegion(b);
        original.GetOrCreateRegion(c);
        TileWorldFile.Save(original, files.Directory);
        var source = TileWorldSource.Open(files.Directory);
        var doc = source.Document;
        var writer = new TileRowWriter();
        var ra = source.EnsureLoaded(a)!;
        var rb = source.EnsureLoaded(b)!;
        var shown = new TileVersion(doc.Collect(null, null, writer).At);

        doc.SetUnderlay(a.OriginX, a.OriginZ, 0, 4);
        TileWorldFile.Save(doc, files.Directory);
        var saved = new TileVersion(doc.Collect(shown, shown, writer).At);
        Assert.True(source.Unload(a));
        var departure = Assert.Single(doc.Collect(saved, shown, writer).Departed);
        Assert.Equal(a, departure.Key);
        Assert.True(departure.Value.Known);
        Assert.True(doc.UnloadedRegionHashes.EditedSince(a, shown.At));

        var rc = source.EnsureLoaded(c)!;
        var reloaded = source.EnsureLoaded(a)!;
        Assert.NotSame(ra, reloaded);
        rb.Markers.Add(new TileMarker { Name = "new" });
        var delta = doc.Collect(saved, shown, writer);
        Assert.Equal(new[] { rb, rc, reloaded }, delta.Loaded.Select(row => row.Region));
        Assert.Equal(new[] { false, true, true }, delta.Loaded.Select(row => row.Arrived));
        Assert.Equal(new[] { true, false, true }, delta.Loaded.Select(row => row.Edited));
        Assert.Empty(delta.Departed);
        rc.Objects.Add(new TileObject { ArchetypeId = "tree" });
        var editedArrival = doc.Collect(saved, shown, writer).Loaded[1];
        Assert.Same(rc, editedArrival.Region);
        Assert.True(editedArrival.Arrived && editedArrival.Edited);
    }

    [NativeFact]
    public unsafe void HandoverKeepsTheOriginalLayerAndRowAfterTheWorldWritesAgain()
    {
        var doc = new TileWorldDocument { PlaneCount = 1 };
        var region = doc.GetOrCreateRegion(default);
        doc.SetUnderlay(0, 0, 0, 4);
        var item = new TileObject { ArchetypeId = "tree" };
        region.Objects.Add(item);
        var writer = new TileRowWriter();
        var first = doc.Collect(null, null, writer);
        doc.SetUnderlay(0, 0, 0, 5);
        item.ArchetypeId = "shrub";
        var next = doc.Collect(new TileVersion(first.At), null, writer);

        var oldRow = Assert.Single(first.Loaded);
        var newRow = Assert.Single(next.Loaded);
        Assert.Equal(4, ((ushort*)oldRow.Layers.Span[1]!.Data)[0]);
        Assert.Equal(5, ((ushort*)newRow.Layers.Span[1]!.Data)[0]);
        Assert.Equal("tree", TilePackedRowReader.Object(oldRow.Objects!, 0).ArchetypeId);
        Assert.Equal("shrub", TilePackedRowReader.Object(newRow.Objects!, 0).ArchetypeId);
        GC.KeepAlive(first);
        GC.KeepAlive(next);
    }
}
