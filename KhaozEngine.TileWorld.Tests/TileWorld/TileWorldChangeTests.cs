using System;
using System.Linq;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

public sealed class TileWorldChangeTests
{
    private static readonly RegionCoord Home = default;

    [NativeFact]
    public void ReplayChecksTheChangedTileAndKeepsPaintBesideIt()
    {
        var world = TileWorldTestData.FlatWorld(planeCount: 1);
        var change = Record(world, () => world.SetUnderlay(1, 1, 0, 2));
        world.SetUnderlay(2, 1, 0, 3);
        world.SetUnderlay(1, 1, 0, 4);
        var refusal = Assert.Throws<TileWorldException>(() => change.Undo(world));
        Assert.Equal(TileWorldRefusal.EditConflict, refusal.Reason);
        Assert.Equal("underlay", refusal.LayerName);
        Assert.Equal(new TileCoord(1, 1, 0), refusal.Tile);
        Assert.Equal((ushort)4, world.GetUnderlay(1, 1, 0));
        world.SetUnderlay(1, 1, 0, 2);
        change.Undo(world);
        Assert.Equal((ushort)1, world.GetUnderlay(1, 1, 0));
        Assert.Equal((ushort)3, world.GetUnderlay(2, 1, 0));
        change.Redo(world);
        Assert.Equal((ushort)2, world.GetUnderlay(1, 1, 0));
        Assert.Equal((ushort)3, world.GetUnderlay(2, 1, 0));
    }

    [NativeFact]
    public void GroundReplayIncludesAFloorReleasedAfterRecording()
    {
        var world = TileWorldTestData.FlatWorld(planeCount: 3);
        var region = world.GetRegion(Home)!;
        world.FillDerivedHeights(region, 1);
        var change = Record(world, () => world.SetCornerHeightCm(3, 4, 0, 20));
        Assert.DoesNotContain(change.Areas(world), area => area.Plane == 1);
        region.Plane(1).Heights = null;
        world.FillDerivedHeights(region, 2);
        Assert.Contains(change.Areas(world), area => area.Plane == 1 && area.Rect == new TileRect(2, 3, 2, 2));
        Assert.Contains(change.Areas(world), area => area.Plane == 2);
        change.Undo(world);
        Assert.Equal(world.PlaneHeightCm, world.CornerHeightCm(3, 4, 1));
    }

    [NativeFact]
    public void ReplayCanOnlyFixAFollowingFloorOverItsRecordedGround()
    {
        var world = TileWorldTestData.FlatWorld(planeCount: 2);
        var region = world.GetRegion(default)!;
        short original = world.CornerHeightCm(3, 4, 1);
        var fix = Record(world, () => world.SetCornerHeightCm(3, 4, 1, (short)(original + 20)));
        fix.Undo(world);
        Assert.Null(region.Plane(1).Heights);
        world.SetCornerHeightCm(5, 6, 0, 19);
        var refusal = Assert.Throws<TileWorldException>(() => fix.Redo(world));
        Assert.Equal(TileWorldRefusal.EditConflict, refusal.Reason);
        Assert.Equal(new TileCoord(5, 6, 1), refusal.Tile);
        Assert.Null(region.Plane(1).Heights);
        world.SetCornerHeightCm(5, 6, 0, 0);
        fix.Redo(world);
        Assert.Equal(original + 20, world.CornerHeightCm(3, 4, 1));
    }

    [NativeTheory]
    [InlineData(0)]
    [InlineData(1)]
    public void AReplayAllocationFailureRestoresEveryLayerAndCanBeRetried(int preceding)
    {
        var world = TileWorldTestData.FlatWorld(planeCount: 1);
        world.SetOverlay(0, 0, 0, 4);
        var change = Record(world, () =>
        {
            world.SetUnderlay(0, 0, 0, 3);
            world.SetOverlay(0, 0, 0, 5);
        });
        TileNativeBlock.FailCreationAfterForTests(preceding);
        try { Assert.Throws<OutOfMemoryException>(() => change.Undo(world)); }
        finally { TileNativeBlock.FailNextCreationForTests(false); }
        Assert.Equal((ushort)3, world.GetUnderlay(0, 0, 0));
        Assert.Equal((ushort)5, world.GetOverlay(0, 0, 0));
        Assert.True(change.MatchesAfter(world));
        change.Undo(world);
        Assert.Equal((ushort)1, world.GetUnderlay(0, 0, 0));
        Assert.Equal((ushort)4, world.GetOverlay(0, 0, 0));
    }

    [NativeFact]
    public void RestoringAReleasedFloorUsesTheOldLatticeAfterTheGroundChanges()
    {
        var world = TileWorldTestData.FlatWorld(planeCount: 2);
        var plane = world.GetRegion(default)!.Plane(1);
        short original = world.CornerHeightCm(2, 3, 1);
        world.SetCornerHeightCm(1, 1, 1, (short)(original + 8));
        var released = Record(world, () => plane.Heights = null);
        world.SetCornerHeightCm(2, 3, 0, 13);
        released.Undo(world);
        Assert.Equal(original, world.CornerHeightCm(2, 3, 1));
        released.Redo(world);
        Assert.Equal(original + 13, world.CornerHeightCm(2, 3, 1));
    }

    [NativeFact]
    public void SparseReplayCannotTurnAReleasedFloorBackIntoAFixedFloor()
    {
        var world = TileWorldTestData.FlatWorld(planeCount: 2);
        world.SetCornerHeightCm(0, 0, 0, (short)-world.PlaneHeightCm);
        short derived = world.CornerHeightCm(0, 0, 1);
        world.SetCornerHeightCm(0, 0, 1, (short)(derived + 15));
        var stroke = Record(world, () => world.SetCornerHeightCm(0, 0, 1, derived));
        var plane = world.GetRegion(default)!.Plane(1);
        plane.Heights = null;
        var refusal = Assert.Throws<TileWorldException>(() => stroke.Undo(world));
        Assert.Equal(TileWorldRefusal.EditConflict, refusal.Reason);
        Assert.Equal("heights", refusal.LayerName);
        Assert.Null(plane.Heights);
    }

    [Fact]
    public void ADeletionCanRestoreItsWholeRegionAndRetakeTheRowsItMoved()
    {
        var world = new TileWorldDocument();
        var west = world.GetOrCreateRegion(default);
        var east = world.GetOrCreateRegion(new(1, 0));
        long id = world.AddObject("tree", 1, 1, 0, 0).Id;
        world.SetMarker("gate", 2, 1, 0);
        var movedAndDeleted = Record(world, () =>
        {
            world.MoveObject(id, 65, 1, 0);
            world.SetMarker("gate", 66, 1, 0);
            world.DeleteRegion(west.Coord);
        });
        movedAndDeleted.Undo(world);
        Assert.Same(west, world.GetRegion(west.Coord));
        Assert.Equal(id, Assert.Single(west.Objects).Id);
        Assert.Equal("gate", Assert.Single(west.Markers).Name);
        Assert.Empty(east.Objects);
        Assert.Empty(east.Markers);
        movedAndDeleted.Redo(world);
        Assert.Null(world.GetRegion(west.Coord));
        Assert.Equal(65, world.FindObject(id)!.X);
        Assert.Equal(66, Assert.Single(east.Markers).X);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WholeRegionChecksTheOrderOfTiedFileRows(bool objects)
    {
        var world = new TileWorldDocument();
        var region = world.GetOrCreateRegion(default);
        if (objects)
        {
            region.Objects.Add(new() { Id = 7, ArchetypeId = "tree", Tags = ["before"] });
            region.Objects.Add(new() { Id = 7, ArchetypeId = "tree", Tags = ["after"] });
        }
        else
        {
            region.Markers.Add(new() { Name = "gate", Tags = ["before"] });
            region.Markers.Add(new() { Name = "gate", Tags = ["after"] });
        }
        var deletion = Record(world, () => world.DeleteRegion(default));
        deletion.Undo(world);
        if (objects) region.Objects.Reverse();
        else region.Markers.Reverse();
        var refusal = Assert.Throws<TileWorldException>(() => deletion.Redo(world));
        Assert.Equal(TileWorldRefusal.EditConflict, refusal.Reason);
        Assert.Equal(region.Coord, refusal.Region);
        if (objects) Assert.Equal(7, refusal.ObjectId);
        else Assert.Equal("gate", refusal.MarkerName);
        Assert.Same(region, world.GetRegion(default));
    }

    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AWholeRegionCanReplayAfterSavingAndLoadingDifferentTileDuplicates(bool reverse)
    {
        using var files = new TempDir();
        string path = files.Sub("duplicate-tiles");
        var world = new TileWorldDocument { Id = "duplicates" };
        var original = world.GetOrCreateRegion(default);
        original.Markers.Add(new() { Name = "gate", X = 3, Tags = ["west"] });
        original.Markers.Add(new() { Name = "gate", X = 5, Tags = ["east"] });
        TileWorldFile.Save(world, path);
        world = TileWorldFile.Load(path);
        var region = world.GetRegion(default)!;
        if (reverse) region.Markers.Reverse();
        var deletion = Record(world, () => world.DeleteRegion(default));
        deletion.Undo(world);
        TileWorldFile.Save(world, path);
        Assert.True(world.Source!.Unload(default));
        var reloaded = world.Source.EnsureLoaded(Home)!;
        Assert.Equal(new[] { 3, 5 }, reloaded.Markers.Select(marker => marker.X));
        deletion.Redo(world);
        Assert.Null(world.GetRegion(default));
    }

    [Fact]
    public void WholeRegionIgnoresTheOrderOfMarkerRowsAtDifferentTiles()
    {
        var world = new TileWorldDocument();
        var region = world.GetOrCreateRegion(default);
        region.Markers.Add(new() { Name = "gate", X = 1 });
        region.Markers.Add(new() { Name = "gate", X = 2 });
        var deletion = Record(world, () => world.DeleteRegion(default));
        deletion.Undo(world);
        region.Markers.Reverse();
        deletion.Redo(world);
        Assert.Null(world.GetRegion(default));
    }

    [Fact]
    public void ReplayingATiedGroupRefusesAnInterveningReorder()
    {
        var world = new TileWorldDocument();
        var region = world.GetOrCreateRegion(Home);
        AddTiedMarkers(region);
        var reversal = Record(world, region.Markers.Reverse);
        region.Markers.Sort(static (a, b) => StringComparer.Ordinal.Compare(
            a.Tags![0] == "a" ? "z" : a.Tags[0], b.Tags![0] == "a" ? "z" : b.Tags[0]));
        var refusal = Assert.Throws<TileWorldException>(() => reversal.Undo(world));
        Assert.Equal(TileWorldRefusal.EditConflict, refusal.Reason);
        Assert.Equal(Home, refusal.Region);
        Assert.Equal("gate", refusal.MarkerName);
        Assert.Equal(new[] { "b", "c", "a" }, TiedTags(region));
    }

    [Fact]
    public void CheckingTheAfterSideCountsIdenticalRowsRemainingAfterADeletion()
    {
        var world = new TileWorldDocument();
        var region = world.GetOrCreateRegion(Home);
        region.Markers.Add(new() { Name = "gate" });
        region.Markers.Add(new() { Name = "gate" });
        var removal = Record(world, () => region.Markers.RemoveAt(0));
        Assert.True(removal.MatchesAfter(world));
        removal.Undo(world);
        Assert.False(removal.MatchesAfter(world));
    }

    [NativeFact]
    public void ATiedGroupReplaysAcrossSaveUnloadAndLoad()
    {
        using var files = new TempDir();
        string path = files.Sub("ordered-group");
        var world = new TileWorldDocument { Id = "ordered-group" };
        AddTiedMarkers(world.GetOrCreateRegion(Home));
        TileWorldFile.Save(world, path);
        world = TileWorldFile.Load(path);
        var region = world.GetRegion(Home)!;
        var reversal = Record(world, region.Markers.Reverse);
        reversal.Undo(world);
        Assert.Equal(new[] { "a", "b", "c" }, TiedTags(region));
        TileWorldFile.Save(world, path);
        Assert.True(world.Source!.Unload(Home));
        region = world.Source.EnsureLoaded(Home)!;
        reversal.Redo(world);
        Assert.Equal(new[] { "c", "b", "a" }, TiedTags(region));
    }

    [Fact]
    public void ATagChangeAndAReorderOfATiedGroupReplayTogether()
    {
        var world = new TileWorldDocument();
        var region = world.GetOrCreateRegion(Home);
        AddTiedMarkers(region);
        var edit = Record(world, () =>
        {
            region.Markers.Reverse();
            region.Markers[0].Tags = ["edited"];
        });
        edit.Undo(world);
        Assert.Equal(new[] { "a", "b", "c" }, TiedTags(region));
        edit.Redo(world);
        Assert.Equal(new[] { "edited", "b", "a" }, TiedTags(region));
    }

    private static void AddTiedMarkers(TileRegion region)
    {
        foreach (string tag in new[] { "a", "b", "c" }) region.Markers.Add(new() { Name = "gate", Tags = [tag] });
    }

    private static string[] TiedTags(TileRegion region) => region.Markers.Select(marker => marker.Tags![0]).ToArray();

    [NativeFact]
    public void WholeRegionComparisonAgreesWithTheNativeWritersRowKeys()
    {
        using var files = new TempDir();
        string path = files.Sub("region-file-order");
        TileWorldFile.Save(new() { Id = "region-file-order", PlaneCount = 2 }, path);
        var world = TileWorldFile.Load(path);
        var creation = Record(world, () =>
        {
            var region = world.GetOrCreateRegion(default);
            region.Objects.Add(new() { Id = 1, ArchetypeId = "tree", Plane = 1 });
            region.Objects.Add(new() { Id = 2, ArchetypeId = "tree", Z = 1 });
            region.Objects.Add(new() { Id = 3, ArchetypeId = "tree", X = 1 });
            region.Objects.Add(new() { Id = 5, ArchetypeId = "tree" });
            region.Objects.Add(new() { Id = 4, ArchetypeId = "tree" });
            region.Markers.Add(new() { Name = "a-high", Plane = 1 });
            region.Markers.Add(new() { Name = "b-south", Z = 1 });
            region.Markers.Add(new() { Name = "c-east", X = 1 });
            region.Markers.Add(new() { Name = "z" });
            region.Markers.Add(new() { Name = "A" });
        });
        TileWorldFile.Save(world, path);
        Assert.True(world.Source!.Unload(default));
        var canonical = world.Source.EnsureLoaded(Home)!;
        Assert.Equal(new long[] { 4, 5, 3, 2, 1 }, canonical.Objects.Select(row => row.Id));
        Assert.Equal(new[] { "A", "z", "c-east", "b-south", "a-high" }, canonical.Markers.Select(row => row.Name));
        Assert.True(creation.MatchesAfter(world));
        creation.Undo(world);
        Assert.Null(world.GetRegion(default));
    }

    [Fact]
    public void RestoringThePlaneCountChecksSurvivingRegions()
    {
        var world = new TileWorldDocument { PlaneCount = 1 };
        var change = Record(world, () => world.PlaneCount = 2);
        var surviving = world.GetOrCreateRegion(default);
        var refusal = Assert.Throws<TileWorldException>(() => change.Undo(world));
        Assert.Equal(TileWorldRefusal.EditConflict, refusal.Reason);
        Assert.Equal(nameof(world.PlaneCount), refusal.Field);
        Assert.Same(surviving, world.GetRegion(default));
        Assert.Equal(2, world.PlaneCount);
    }

    [NativeFact]
    public void CheckingTheAfterSideRequiresItsUnloadedRegion()
    {
        using var files = new TempDir();
        string path = files.Sub("after");
        var world = new TileWorldDocument { Id = "after" };
        world.GetOrCreateRegion(default);
        TileWorldFile.Save(world, path);
        world = TileWorldFile.Load(path);
        var change = Record(world, () => world.SetUnderlay(3, 3, 0, 2));
        TileWorldFile.Save(world, path);
        Assert.True(world.Source!.Unload(default));
        var refusal = Assert.Throws<TileWorldException>(() => change.MatchesAfter(world));
        Assert.Equal(TileWorldRefusal.RegionNotLoaded, refusal.Reason);
        Assert.Equal(new RegionCoord(0, 0), refusal.Region);
        world.Source.EnsureLoaded(Home);
        Assert.True(change.MatchesAfter(world));
        world.SetUnderlay(3, 3, 0, 4);
        Assert.False(change.MatchesAfter(world));
    }

    [NativeFact]
    public void ReplayAcceptsTheSavedRotationAndEmptyTags()
    {
        using var files = new TempDir();
        string path = files.Sub("file-object-values");
        var world = new TileWorldDocument { Id = "file-object-values" };
        world.GetOrCreateRegion(Home);
        long id = world.AddObject("tree", 1, 1, 0, 3, ["before"]).Id;
        TileWorldFile.Save(world, path);
        world = TileWorldFile.Load(path);
        var edited = Record(world, () =>
        {
            var item = world.FindObject(id)!;
            item.Rotation = 4;
            item.Tags = [];
        });
        TileWorldFile.Save(world, path);
        Assert.True(world.Source!.Unload(Home));
        world.Source.EnsureLoaded(Home);
        Assert.Equal(0, world.FindObject(id)!.Rotation);
        Assert.Null(world.FindObject(id)!.Tags);
        Assert.True(edited.MatchesAfter(world));
        edited.Undo(world);
        Assert.Equal(3, world.FindObject(id)!.Rotation);
        Assert.Equal("before", Assert.Single(world.FindObject(id)!.Tags!));
        edited.Redo(world);
        Assert.Equal(4, world.FindObject(id)!.Rotation);
        Assert.Empty(world.FindObject(id)!.Tags!);
    }

    [NativeFact]
    public void ANewCopyInAnUnloadedRegionBlocksReplayAndGivenIds()
    {
        using var files = new TempDir();
        string path = files.Sub("unloaded-id");
        var world = new TileWorldDocument { Id = "unloaded-id" };
        world.GetOrCreateRegion(default);
        world.GetOrCreateRegion(new(1, 0));
        long id = world.AddObject("tree", 1, 1, 0, 0).Id;
        TileWorldFile.Save(world, path);
        world = TileWorldFile.Load(path);
        var removal = Record(world, () => world.RemoveObject(id));
        world.AddObjectWithId(id, "tree", 65, 1, 0, 0, null);
        TileWorldFile.Save(world, path);
        var east = new RegionCoord(1, 0);
        Assert.True(world.Source!.Unload(east));
        var refusal = Assert.Throws<TileWorldException>(() => removal.Undo(world));
        Assert.Equal(TileWorldRefusal.EditConflict, refusal.Reason);
        Assert.Equal(east, refusal.Region);
        Assert.Equal(id, refusal.ObjectId);
        var reserved = Assert.Throws<TileWorldException>(() => world.RequireFreeReplayObjectId(id));
        Assert.Equal(TileWorldRefusal.EditConflict, reserved.Reason);
        Assert.Equal(east, reserved.Region);
        Assert.Equal(id, reserved.ObjectId);
        Assert.Empty(world.GetRegion(default)!.Objects);
    }

    [NativeFact]
    public void ALoadRolledBackByAChildCannotMakeAnUnloadedDeletionRecordable()
    {
        using var files = new TempDir();
        string path = files.Sub("unloaded-deletion");
        var world = new TileWorldDocument { Id = "unloaded-deletion" };
        world.GetOrCreateRegion(default);
        TileWorldFile.Save(world, path);
        var source = TileWorldSource.Open(path);
        using (var parent = TileWorldStep.Begin(source.Document))
        {
            using (TileWorldStep.Begin(source.Document)) Assert.NotNull(source.EnsureLoaded(Home));
            Assert.True(source.Document.DeleteRegion(default));
            var refusal = Assert.Throws<TileWorldException>(() => parent.Record());
            Assert.Equal(TileWorldRefusal.RegionNotLoaded, refusal.Reason);
            Assert.Equal(new RegionCoord(0, 0), refusal.Region);
        }
        Assert.True(source.IsKnown(default));
        Assert.NotNull(source.EnsureLoaded(Home));
    }

    [Fact]
    public void ReplayingOneHeaderFieldKeepsOtherFieldsAndDetectsItsOwnConflict()
    {
        var world = new TileWorldDocument { Id = "header", DisplayName = "before" };
        var change = Record(world, () => world.DisplayName = "after");
        world.CatalogPaths.Add("beside.json");
        world.TileSize = 1.25f;
        change.Undo(world);
        Assert.Equal("before", world.DisplayName);
        Assert.Equal("beside.json", Assert.Single(world.CatalogPaths));
        Assert.Equal(1.25f, world.TileSize);
        world.DisplayName = "direct";
        var refusal = Assert.Throws<TileWorldException>(() => change.Redo(world));
        Assert.Equal(TileWorldRefusal.EditConflict, refusal.Reason);
        Assert.Equal(nameof(world.DisplayName), refusal.Field);
        Assert.Equal("direct", world.DisplayName);
    }

    [Fact]
    public void RestoringAFoliageLayerKeepsItsSlotAndAnIndependentReplacement()
    {
        var world = new TileWorldDocument();
        var first = Foliage("first", 7);
        var middle = Foliage("middle", 8);
        world.SetFoliageLayer(first);
        world.SetFoliageLayer(middle);
        world.SetFoliageLayer(Foliage("last", 9));
        var removal = Record(world, () => world.RemoveFoliageLayer(middle.Id));
        var replacement = Foliage("last", 3);
        world.SetFoliageLayer(replacement);
        removal.Undo(world);
        Assert.Equal(new[] { first, middle, replacement }, world.FoliageLayers);
        removal.Redo(world);
        Assert.Equal(new[] { first, replacement }, world.FoliageLayers);
    }

    [Fact]
    public void ReplayingAClearanceFieldKeepsTheOtherClearanceFields()
    {
        var world = new TileWorldDocument();
        var first = new TileClearanceSettings("meshes", 0.1f, "first");
        world.SetClearance(first);
        var changed = Record(world, () => world.SetClearance(first.With("meshes", 0.2f, "first")));
        world.SetClearance(world.Clearance!.With("meshes", 0.2f, "beside"));
        changed.Undo(world);
        Assert.Equal(first.CellSize, world.Clearance!.CellSize);
        Assert.Equal("beside", world.Clearance.WaiverTag);
    }

    internal static TileFoliageLayer Foliage(string id, byte density) =>
        new(id, 0, 0f, 0f, 1f, 1, 1, [density], 1, 1f, 1f, 1f, 0f, [new("grass", 1f)]);

    internal static TileWorldChange Record(TileWorldDocument world, Action work)
    {
        using var step = TileWorldStep.Begin(world);
        work();
        var change = step.Record();
        step.Keep();
        return change;
    }
}
