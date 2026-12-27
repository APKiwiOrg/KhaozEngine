using System;
using System.Collections.Generic;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

public sealed class TileObjectTransactionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ThrowingTagsLeaveTheObjectAllocatorAndRegionUnchanged(bool explicitId)
    {
        var document = new TileWorldDocument();
        var region = document.GetOrCreateRegion(default);
        region.ObjectRows.Mark();
        region.Dirty = false;
        var before = (document.Now, region.ChangedAt, region.EditedAt, document.NextObjectId);
        long id = before.NextObjectId + 4;

        Assert.Throws<InvalidOperationException>(() =>
        {
            if (explicitId) document.AddObjectWithId(id, "crate", 0, 0, 0, 0, ThrowingTags());
            else document.AddObject("crate", 0, 0, 0, 0, ThrowingTags());
        });

        Assert.Empty(region.Objects);
        Assert.Null(document.FindObject(id));
        Assert.False(region.Dirty);
        Assert.Equal(before, (document.Now, region.ChangedAt, region.EditedAt, document.NextObjectId));

        var placed = document.AddObject("crate", 0, 0, 0, 0);
        Assert.Equal(before.NextObjectId, placed.Id);
        Assert.Same(placed, document.FindObject(placed.Id));
        Assert.True(region.EditedAt > before.Now);
        Assert.Equal((document.Now, document.Now), (region.ChangedAt, region.EditedAt));
    }

    [Fact]
    public void AnAllocatorBehindTheIdsOfItsWorldMovesOnWithEachRefusal()
    {
        var document = new TileWorldDocument();
        document.GetOrCreateRegion(default);
        document.AddObjectWithId(1, "crate", 0, 0, 0, 0, null);
        document.NextObjectId = 1;

        var refusal = Assert.Throws<TileWorldException>(() => document.AddObject("crate", 1, 0, 0, 0));
        Assert.Equal((TileWorldRefusal.ObjectIdDuplicate, 1L), (refusal.Reason, refusal.ObjectId));
        Assert.Equal(2, document.AddObject("crate", 1, 0, 0, 0).Id);
    }

    [Fact]
    public void AReentrantPlacementRefusalTakesNoId()
    {
        var document = new TileWorldDocument();
        var region = document.GetOrCreateRegion(default);
        var placed = document.AddObject("crate", 0, 0, 0, 0);
        long before = document.NextObjectId;

        Assert.Equal(0, region.Objects.RemoveAll(_ =>
        {
            Assert.Throws<InvalidOperationException>(() => document.AddObject("crate", 1, 0, 0, 0));
            return false;
        }));
        Assert.Equal(before, document.NextObjectId);
        Assert.Same(placed, Assert.Single(region.Objects));
    }

    [Fact]
    public void ATagSequenceCanAllocateAnotherObjectBeforeTheOuterPlacementTakesItsId()
    {
        var document = new TileWorldDocument();
        var region = document.GetOrCreateRegion(default);
        long expected = document.NextObjectId;
        var outer = document.AddObject("outer", 0, 0, 0, 0, Tags());

        Assert.Collection(region.Objects,
            inner => Assert.Equal(expected, inner.Id),
            appended => Assert.Same(outer, appended));
        Assert.Equal(expected + 1, outer.Id);
        Assert.Equal("tag", Assert.Single(outer.Tags!));

        IEnumerable<string> Tags()
        {
            document.AddObject("inner", 0, 0, 0, 0);
            yield return "tag";
        }
    }

    [Fact]
    public void ThrowingTagsLeaveTheOldMarkerAndItsRegionUnchanged()
    {
        var document = new TileWorldDocument();
        var from = document.GetOrCreateRegion(default);
        var to = document.GetOrCreateRegion(new RegionCoord(1, 0));
        var marker = document.SetMarker("entrance", 0, 0, 0, ["old"]);
        from.MarkerRows.Mark();
        to.MarkerRows.Mark();
        from.Dirty = to.Dirty = false;
        ulong before = document.Now;

        Assert.Throws<InvalidOperationException>(() => document.SetMarker(marker.Name, TileRegion.Size, 0, 0, ThrowingTags()));
        Assert.Same(marker, document.FindMarker(marker.Name));
        Assert.Equal("old", Assert.Single(marker.Tags!));
        Assert.Empty(to.Markers);
        Assert.False(from.Dirty);
        Assert.False(to.Dirty);
        Assert.Equal(before, document.Now);

        var replaced = document.SetMarker(marker.Name, TileRegion.Size, 0, 0, ["replacement"]);
        Assert.Empty(from.Markers);
        Assert.Same(replaced, Assert.Single(to.Markers));
        Assert.Equal(before + 2, document.Now);
        to.MarkerRows.Mark();
        Assert.True(document.RemoveMarker(replaced.Name));
        Assert.Equal(before + 3, to.EditedAt);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MovingAnObjectRecordsTheRegionsThatChanged(bool acrossRegions)
    {
        var document = new TileWorldDocument();
        var from = document.GetOrCreateRegion(default);
        var to = document.GetOrCreateRegion(new RegionCoord(1, 0));
        var item = document.AddObject("crate", 0, 0, 0, 0);
        from.ObjectRows.Mark();
        to.ObjectRows.Mark();
        from.Dirty = to.Dirty = false;
        ulong before = document.Now;
        ulong independentEdit = to.EditedAt;
        int x = acrossRegions ? TileRegion.Size : 1;

        document.MoveObject(item.Id, x, 2, 1);

        Assert.Same(item, document.FindObject(item.Id));
        Assert.Equal(new TileCoord(x, 2, 1), item.Coord);
        Assert.True(from.Dirty);
        Assert.Equal(before + 1, from.EditedAt);
        Assert.Equal(acrossRegions, to.Dirty);
        Assert.Equal(acrossRegions ? before + 2 : independentEdit, to.EditedAt);
        Assert.Same(item, Assert.Single((acrossRegions ? to : from).Objects));
        Assert.Empty((acrossRegions ? from : to).Objects);
    }

    [Fact]
    public void ALoadedRegionRecordsItsFirstObjectAndMarkerEditsBeforeARead()
    {
        using var files = new TempDir();
        string path = files.Sub("world");
        var authored = new TileWorldDocument { Id = "placed" };
        authored.GetOrCreateRegion(default);
        authored.AddObject("crate", 0, 0, 0, 0);
        authored.SetMarker("entrance", 0, 0, 0);
        TileWorldFile.Save(authored, path);
        var source = TileWorldSource.Open(path);
        var region = source.EnsureLoaded(default(RegionCoord))!;
        Assert.Equal(0UL, region.EditedAt);
        ulong before = source.Document.Now;

        Assert.Single(region.Objects).X = 1;
        Assert.Equal(before + 1, region.EditedAt);
        Assert.Single(region.Markers).Z = 1;
        Assert.Equal(before + 2, region.EditedAt);
        Assert.False(region.Dirty);
    }

    private static IEnumerable<string> ThrowingTags()
    {
        yield return "first";
        throw new InvalidOperationException();
    }
}
