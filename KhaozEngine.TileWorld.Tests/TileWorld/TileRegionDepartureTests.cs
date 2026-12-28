using System;
using System.Collections.Generic;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

public sealed class TileRegionDepartureTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnOwnedRegionCannotJoinAnotherSlot(bool anotherWorld)
    {
        var source = new TileWorldDocument();
        var target = anotherWorld ? new TileWorldDocument() : source;
        var region = source.GetOrCreateRegion(default);
        var item = source.AddObject("crate", 0, 0, 0, 0);
        ulong sourceBefore = source.Now, targetBefore = target.Now;

        Assert.Throws<InvalidOperationException>(() => target.RestoreRegion(region));

        Assert.Equal((sourceBefore, targetBefore), (source.Now, target.Now));
        Assert.Same(region, Assert.Single(source.Regions).Value);
        Assert.Same(item, source.FindObject(item.Id));
        if (anotherWorld) Assert.Empty(target.Regions);
    }

    [Fact]
    public void OccupiedCoordinatesAndRefusedReservationLeaveTheIncomingRegionFree()
    {
        var document = new TileWorldDocument();
        var held = document.GetOrCreateRegion(default);
        var candidate = new TileRegion(default, document.PlaneCount);
        candidate.Objects.Add(new() { Id = 12 });
        ulong before = document.Now;
        Assert.Throws<ArgumentException>(() => document.AttachRegion(candidate));
        Assert.Same(held, document.GetRegion(default));
        Assert.Equal(before, document.Now);

        var target = new TileWorldDocument();
        target.UnloadedRegionHashes.Add(default, "source-hash");
        before = target.Now;
        TileRegionTable.FailNextReserveForTests();
        try { Assert.Throws<OutOfMemoryException>(() => target.AttachRegion(candidate)); }
        finally { TileRegionTable.FailNextReserveForTests(false); }

        Assert.Equal(before, target.Now);
        Assert.Empty(target.Regions);
        Assert.Null(target.FindObject(12));
        Assert.Equal("source-hash", target.UnloadedRegionHashes[default]);
        target.AttachRegion(candidate);
        Assert.Same(candidate, target.GetRegion(default));
        Assert.Same(Assert.Single(candidate.Objects), target.FindObject(12));
    }

    [Fact]
    public void RegionsExposeAReadOnlyArrivalOrderAcrossRemoveAndRestore()
    {
        var document = new TileWorldDocument();
        var first = document.GetOrCreateRegion(default);
        var second = document.GetOrCreateRegion(new RegionCoord(1, 0));
        Assert.False(document.Regions is IDictionary<RegionCoord, TileRegion>);
        Assert.True(document.RemoveRegion(first.Coord));
        document.RestoreRegion(first);
        Assert.Equal(new[] { second.Coord, first.Coord }, document.Regions.Keys);
        Assert.Equal(new[] { second, first }, document.Regions.Values);
    }

    [Fact]
    public void SavedEditsSurviveUnloadAndReloadUntilForgotten()
    {
        using var files = new TempDir();
        string path = files.Sub("world");
        SaveMarkedWorld(path);
        var source = TileWorldSource.Open(path);
        var document = source.Document;
        var hashes = document.UnloadedRegionHashes;
        RegionCoord key = default;
        var original = source.EnsureLoaded(key)!;
        ulong beforeEdit = document.Now;
        document.SetMarker("gate", 1, 0, 0);
        ulong edited = original.EditedAt;
        TileWorldFile.Save(document, path);
        Assert.True(source.Unload(key));
        TileDeparture first = hashes.Since(edited)[key];
        Assert.True(first.Known);
        Assert.Equal(hashes[key], first.FileHash);
        Assert.True(hashes.EditedSince(key, beforeEdit));

        var reloaded = source.EnsureLoaded(key)!;
        Assert.NotSame(original, reloaded);
        Assert.Equal(0UL, reloaded.EditedAt);
        Assert.Empty(hashes.Since(first.At));
        Assert.True(hashes.EditedSince(key, beforeEdit));
        Assert.True(source.Unload(key));
        TileDeparture last = hashes.Since(first.At)[key];

        document.Forget(last.At);

        Assert.False(hashes.EditedSince(key, beforeEdit));
        Assert.Equal(last, hashes.Since(beforeEdit)[key]);
        Assert.Equal(last.FileHash, hashes[key]);
    }

    [Fact]
    public void AWalkOverTheKnownRegionsCanUnloadEachOfThem()
    {
        using var files = new TempDir();
        string path = files.Sub("world");
        // Three entries fill the smallest table of the source.
        var saved = new TileWorldDocument { Id = "walk" };
        for (int x = 0; x < 3; x++) saved.GetOrCreateRegion(new(x, 0));
        TileWorldFile.Save(saved, path);
        var source = TileWorldSource.Open(path);
        foreach (var key in source.KnownRegions) source.EnsureLoaded(key);
        Assert.Equal(3, source.Document.Regions.Count);

        foreach (var key in source.KnownRegions) Assert.True(source.Unload(key));

        Assert.Empty(source.Document.Regions);
        Assert.Equal(3, source.KnownRegions.Count);
    }

    [Fact]
    public void ResidencyAloneIsNotAnEditAndDeletingAnUnloadedRegionIs()
    {
        using var files = new TempDir();
        string path = files.Sub("world");
        SaveMarkedWorld(path);
        var source = TileWorldSource.Open(path);
        var document = source.Document;
        var hashes = document.UnloadedRegionHashes;
        RegionCoord key = default;
        ulong before = document.Now;
        var region = source.EnsureLoaded(key)!;
        Assert.True(source.Unload(key));
        Assert.True(hashes.Since(before)[key].Known);
        Assert.False(hashes.EditedSince(key, before));

        Assert.True(document.DeleteRegion(key));
        var deleted = hashes.Since(before)[key];
        Assert.False(deleted.Known);
        Assert.Null(deleted.FileHash);
        Assert.True(hashes.EditedSince(key, before));
        document.Forget(deleted.At);
        Assert.Empty(hashes.Since(before));
        Assert.False(hashes.EditedSince(key, before));

        document.RestoreRegion(region);
        Assert.Empty(hashes.Since(before));
        Assert.True(hashes.EditedSince(key, deleted.At));
        Assert.Same(region, document.GetRegion(key));
    }

    [Fact]
    public void RemovingARegionThatNoSourceCanBringBackIsAnEdit()
    {
        var document = new TileWorldDocument();
        RegionCoord key = default;
        document.AttachRegion(new TileRegion(key, document.PlaneCount));
        ulong before = document.Now;
        Assert.False(document.UnloadedRegionHashes.EditedSince(key, 0));

        Assert.True(document.RemoveRegion(key));

        Assert.Equal(new TileDeparture(document.Now, false, null), document.UnloadedRegionHashes.Since(before)[key]);
        Assert.True(document.UnloadedRegionHashes.EditedSince(key, before));
    }

    [Fact]
    public void KnownHashWritesRetainOrderAndReportEvenAnOverlapWithAResident()
    {
        var document = new TileWorldDocument();
        var first = new RegionCoord(-2, 3);
        var second = new RegionCoord(2, -3);
        document.GetOrCreateRegion(first);
        var hashes = document.UnloadedRegionHashes;

        hashes.Add(first, null!);
        hashes.Add(second, "hash");
        Assert.Null(hashes.Since(0)[first].FileHash);
        ulong before = document.Now;
        Assert.Throws<ArgumentException>(() => hashes.Add(second, "duplicate"));
        Assert.Equal(before, document.Now);
        hashes[second] = "hash";
        Assert.Equal(new TileDeparture(before + 1, true, "hash"), hashes.Since(before)[second]);
        Assert.Equal(new[] { first, second }, hashes.Keys);

        Assert.True(hashes.Remove(first));
        hashes.Add(first, "another");
        Assert.Equal(new[] { second, first }, hashes.Keys);
        Assert.Equal(new[] { "hash", "another" }, hashes.Values);
        hashes.Clear();
        Assert.Empty(hashes);
        before = document.Now;
        Assert.False(hashes.Remove(first));
        hashes.Clear();
        Assert.Equal(before, document.Now);
    }

    internal static void SaveMarkedWorld(string path)
    {
        var document = new TileWorldDocument { Id = "regions" };
        document.GetOrCreateRegion(default);
        document.SetMarker("gate", 0, 0, 0);
        TileWorldFile.Save(document, path);
    }
}
