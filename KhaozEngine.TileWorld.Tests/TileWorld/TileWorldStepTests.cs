using System;
using System.IO;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

public sealed class TileWorldStepTests
{
    [Fact]
    public void RollbackRestoresTheRegionSlotsAndObjectIndex()
    {
        var world = new TileWorldDocument();
        var first = world.GetOrCreateRegion(default);
        var east = world.GetOrCreateRegion(new(1, 0));
        var item = world.AddObject("tree", 65, 1, 0, 0);
        using (TileWorldStep.Begin(world))
        {
            world.DeleteRegion(first.Coord);
            world.GetOrCreateRegion(new(2, 0));
            world.RemoveObject(item.Id);
            world.RebuildObjectIndex();
        }

        Assert.Same(item, world.FindObject(item.Id));
        Assert.Equal(new[] { first, east }, world.Regions.Values);
        Assert.True(world.DeleteRegion(east.Coord));
        Assert.Same(first, Assert.Single(world.Regions.Values));
    }

    [Fact]
    public void AnInnerRollbackAdvancesTimeAndKeepsTheOuterWork()
    {
        var world = new TileWorldDocument { DisplayName = "original" };
        var region = world.GetOrCreateRegion(default);
        region.Dirty = false;
        using (var outer = TileWorldStep.Begin(world))
        {
            world.DisplayName = "outer";
            ulong before;
            using (var inner = TileWorldStep.Begin(world))
            {
                Assert.True(inner.IsUntouched);
                region.Dirty = false;
                Assert.False(inner.IsUntouched);
                region.Dirty = true;
                world.DisplayName = "inner";
                before = world.Now;
            }
            Assert.Equal(before + 1, world.Now);
            Assert.False(region.Dirty);
            Assert.Equal("outer", world.DisplayName);
        }
        Assert.Equal("original", world.DisplayName);
    }

    [Fact]
    public void TheRegionThatJoinedIsRestoredBeforeItLeaves()
    {
        var world = new TileWorldDocument();
        var region = new TileRegion(default, world.PlaneCount);
        var marker = new TileMarker { Name = "gate" };
        region.Markers.Add(marker);
        using (TileWorldStep.Begin(world))
        {
            world.RestoreRegion(region);
            marker.Name = "moved";
        }
        Assert.Null(world.GetRegion(region.Coord));
        Assert.Equal("gate", marker.Name);
        Assert.Same(marker, Assert.Single(region.Markers));
        world.RestoreRegion(region);
        Assert.Same(region, world.GetRegion(region.Coord));
    }

    [Fact]
    public void ARegionThatLeavesRollbackGivesBackObjectsFromTheWorld()
    {
        var world = new TileWorldDocument();
        var original = world.GetOrCreateRegion(default);
        var item = world.AddObject("tree", 1, 1, 0, 0);
        var joining = new TileRegion(new(1, 0), world.PlaneCount);
        var native = new TileObject { Id = 20, ArchetypeId = "bush" };
        joining.Objects.Add(native);
        using (TileWorldStep.Begin(world))
        {
            original.Objects.Remove(item);
            joining.Objects.Add(item);
            world.RestoreRegion(joining);
        }
        Assert.Same(item, Assert.Single(original.Objects));
        Assert.Same(item, world.FindObject(item.Id));
        Assert.Same(native, Assert.Single(joining.Objects));
        Assert.Null(world.GetRegion(joining.Coord));
    }

    [NativeFact]
    public void FailedStepRestoresHeldLayersAndTagsInPlace()
    {
        var world = new TileWorldDocument();
        var region = world.GetOrCreateRegion(default);
        world.SetUnderlay(0, 0, 0, 3);
        var plane = region.Plane(0);
        var layer = plane.Underlay!;
        var item = world.AddObject("tree", 1, 1, 0, 0, ["old"]);
        var tags = item.Tags!;
        using (TileWorldStep.Begin(world))
        {
            world.SetUnderlay(0, 0, 0, 6);
            region.Planes[0] = new();
            tags[0] = "changed";
            item.Tags = ["replacement"];
            item.Rotation = 2;
            world.RemoveObject(item.Id);
        }
        Assert.Same(plane, region.Plane(0));
        Assert.Same(layer, plane.Underlay);
        Assert.Equal((ushort)3, layer[0]);
        Assert.Same(item, world.FindObject(item.Id));
        Assert.Same(tags, item.Tags);
        Assert.Equal("old", Assert.Single(tags));
        Assert.Equal(0, item.Rotation);
    }

    [NativeFact]
    public void RollbackLeavesAPlaneAndTagsWithTheWorldThatReceivedThem()
    {
        var world = new TileWorldDocument();
        var region = world.GetOrCreateRegion(default);
        world.SetUnderlay(0, 0, 0, 3);
        var plane = region.Plane(0);
        var item = world.AddObject("tree", 1, 1, 0, 0, ["old"]);
        var tags = item.Tags!;
        var other = new TileWorldDocument();
        var recipient = other.GetOrCreateRegion(default);
        var otherItem = other.AddObject("tree", 2, 2, 0, 0);
        using (TileWorldStep.Begin(world))
        {
            region.Planes[0] = new();
            recipient.Planes[0] = plane;
            item.Tags = null;
            otherItem.Tags = tags;
            using var committed = TileWorldStep.Begin(other);
            other.SetUnderlay(0, 0, 0, 8);
            tags.Add("other");
            committed.Keep();
        }
        Assert.Same(plane, recipient.Plane(0));
        Assert.Same(tags, otherItem.Tags);
        Assert.Equal(new[] { "old", "other" }, tags);
        Assert.Equal((ushort)8, other.GetUnderlay(0, 0, 0));
        Assert.NotSame(plane, region.Plane(0));
        Assert.NotSame(tags, item.Tags);
        Assert.Equal("old", Assert.Single(item.Tags!));
        Assert.Equal((ushort)3, world.GetUnderlay(0, 0, 0));
    }

    [NativeFact]
    public void TheTileRecordKeepsOnlyTheTilesThatChanged()
    {
        var world = new TileWorldDocument();
        world.GetOrCreateRegion(default);
        world.SetUnderlay(1, 0, 0, 4);
        using var step = TileWorldStep.Begin(world);
        world.SetUnderlay(1, 0, 0, 4);
        world.SetUnderlay(2, 0, 0, 4);
        var record = step.Record();
        var layer = Assert.Single(Assert.Single(record.Regions).Layers);
        Assert.Equal((ushort)2, Assert.Single(layer.Tiles));
        Assert.Equal((ushort)0, Assert.Single(layer.Before));
        Assert.Equal((ushort)4, Assert.Single(layer.After));
        Assert.Equal(new TileRect(2, 0, 1, 1), Assert.Single(record.Areas(world)).Rect);
    }

    [Fact]
    public void ARecordKeepsAnObjectEditAlongsideTileEdits()
    {
        var world = new TileWorldDocument();
        world.GetOrCreateRegion(default);
        var item = world.AddObject("tree", 1, 1, 0, 0);
        using var step = TileWorldStep.Begin(world);
        item.Rotation = 1;
        var row = Assert.Single(step.Record().Objects);
        Assert.Equal(0, row.Before!.Rotation);
        Assert.Equal(1, row.After!.Rotation);
    }

    [NativeFact]
    public void FailedSourceEditsRestoreTheKnownRegionsAndMarkerIndex()
    {
        using var files = new TempDir();
        string path = files.Sub("source-step");
        var world = new TileWorldDocument { Id = "source-step" };
        var west = world.GetOrCreateRegion(default);
        var east = world.GetOrCreateRegion(new(1, 0));
        world.SetMarker("gate", east.Coord.OriginX, 0, 0);
        TileWorldFile.Save(world, path);

        var source = TileWorldSource.Open(path);
        var loaded = source.EnsureLoaded(west.Coord);
        using (TileWorldStep.Begin(source.Document))
        {
            Assert.True(source.Unload(west.Coord));
            Assert.True(source.Document.DeleteRegion(east.Coord));
        }

        Assert.Same(loaded, source.Document.GetRegion(west.Coord));
        Assert.Null(source.Document.GetRegion(east.Coord));
        Assert.True(source.IsKnown(east.Coord));
        Assert.Equal(new TileCoord(east.Coord.OriginX, 0, 0), source.FindMarker("gate")!.Coord);
        var refusal = Assert.Throws<TileWorldException>(() => source.Document.GetOrCreateRegion(east.Coord));
        Assert.Equal(TileWorldRefusal.RegionNotLoaded, refusal.Reason);
        Assert.NotNull(source.EnsureLoaded(east.Coord));
    }

    [NativeFact]
    public void RollbackMakesSavedContentAskAgain()
    {
        using var files = new TempDir();
        string path = files.Sub("step-save");
        var world = new TileWorldDocument { Id = "step" };
        world.TrackSavedContent();
        TileWorldFile.Save(world, path);
        world.DisplayName = "unsaved";
        using (TileWorldStep.Begin(world))
        {
            world.DisplayName = "";
            Assert.True(world.SavedContent!.Matches(world));
        }
        Assert.False(world.SavedContent!.Matches(world));
        TileWorldFile.Save(world, path);
        var loaded = TileWorldFile.Load(path);
        Assert.Equal("unsaved", loaded.DisplayName);
    }

    [NativeFact]
    public void AFailedStepPersistsTheAdvancedAllocator()
    {
        using var files = new TempDir();
        string path = files.Sub("allocator");
        var world = new TileWorldDocument { Id = "allocator" };
        TileWorldFile.Save(world, path);
        long allocated;
        using (TileWorldStep.Begin(world)) allocated = world.AllocateObjectId();
        TileWorldFile.Save(world, path);
        Assert.Equal(allocated + 1, TileWorldFile.Load(path).AllocateObjectId());
    }

    [Fact]
    public void SaveInsideAStepRefusesBeforeItCreatesTheDestination()
    {
        using var files = new TempDir();
        string path = files.Sub("refused-save");
        var world = new TileWorldDocument { Id = "refused-save" };
        using var step = TileWorldStep.Begin(world);
        var refusal = Assert.Throws<TileWorldException>(() => TileWorldFile.Save(world, path));
        Assert.Equal(TileWorldRefusal.StepRunning, refusal.Reason);
        Assert.False(Directory.Exists(path));
    }
}
