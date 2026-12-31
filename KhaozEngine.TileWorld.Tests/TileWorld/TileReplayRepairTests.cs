using System;
using System.Linq;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Tests.TileWorld.TileWorldChangeTests;

namespace KhaozEngine.Tests.TileWorld;

public sealed class TileReplayRepairTests
{
    [NativeTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void ReplacingARegionRequiresLoadingItsOriginal(bool load, bool replace)
    {
        using var files = new TempDir();
        string path = files.Sub("region-replacement");
        var original = TileWorldTestData.FlatWorld(planeCount: 1);
        TileWorldFile.Save(original, path);
        var source = TileWorldSource.Open(path);
        var world = source.Document;
        var coord = new RegionCoord(0, 0);
        if (load) Assert.NotNull(source.EnsureLoaded(coord));

        void Edit()
        {
            Assert.True(world.DeleteRegion(coord));
            if (replace) world.GetOrCreateRegion(coord);
        }

        if (load)
        {
            var change = Record(world, Edit);
            Assert.Equal(0, world.GetUnderlay(0, 0, 0));
            change.Undo(world);
            Assert.Equal(original.GetUnderlay(0, 0, 0), world.GetUnderlay(0, 0, 0));
        }
        else
        {
            var refusal = Assert.Throws<TileWorldException>(() => Record(world, Edit));
            Assert.Equal(TileWorldRefusal.RegionNotLoaded, refusal.Reason);
            Assert.Equal(coord, refusal.Region);
            Assert.NotNull(source.EnsureLoaded(coord));
            Assert.Equal(original.GetUnderlay(0, 0, 0), world.GetUnderlay(0, 0, 0));
        }
    }

    [Fact]
    public void UndoOfATiedRowValueEditRefusesAnInterveningReorder()
    {
        var world = new TileWorldDocument();
        var region = world.GetOrCreateRegion(default);
        var first = Marker("a");
        region.Markers.Add(first);
        region.Markers.Add(Marker("b"));
        var change = Record(world, () => first.Tags![0] = "A");
        region.Markers.Reverse();
        var refusal = Assert.Throws<TileWorldException>(() => change.Undo(world));
        Assert.Equal((TileWorldRefusal.EditConflict, "gate"), (refusal.Reason, refusal.MarkerName));
        Assert.Equal(new[] { "b", "A" }, region.Markers.Select(row => row.Tags![0]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UndoReturnsTiedObjectsToTheirOrderWhenAnEditMakesTwoRowsEqual(bool reverseFirst)
    {
        var world = new TileWorldDocument();
        var region = world.GetOrCreateRegion(default);
        region.Objects.Add(new() { Id = 1, ArchetypeId = "tree", X = 3, Z = 3, Tags = ["east"] });
        region.Objects.Add(new() { Id = 1, ArchetypeId = "tree", X = 3, Z = 3, Tags = ["west"] });
        if (reverseFirst)
            region.Objects.Add(new() { Id = 1, ArchetypeId = "tree", X = 3, Z = 3, Tags = ["south"] });
        var reversal = reverseFirst ? Record(world, region.Objects.Reverse) : null;
        var change = Record(world, () => region.Objects[0].Tags = ["west"]);
        change.Undo(world);
        reversal?.Undo(world);
        Assert.Equal(reverseFirst ? new[] { "east", "west", "south" } : new[] { "east", "west" },
            region.Objects.Select(row => row.Tags![0]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UndoRestoresTheOriginalTiedOrderAfterAnExchangeOrReplacement(bool replace)
    {
        var world = new TileWorldDocument();
        var region = world.GetOrCreateRegion(default);
        region.Markers.Add(Marker("east"));
        region.Markers.Add(Marker("west"));
        var change = Record(world, () =>
        {
            if (replace)
            {
                region.Markers.RemoveAt(0);
                region.Markers.Add(Marker("new"));
            }
            else
            {
                region.Markers[0].Tags = ["west"];
                region.Markers[1].Tags = ["east"];
            }
        });
        Assert.True(change.HasChanges);
        change.Undo(world);
        Assert.Equal(new[] { "east", "west" }, region.Markers.Select(row => row.Tags![0]));
    }

    [Fact]
    public void UndoOfAValueEditKeepsTheObjectHeldByTheCaller()
    {
        var world = new TileWorldDocument();
        world.GetOrCreateRegion(default);
        var item = world.AddObject("tree", 1, 1, 0, 0);
        var change = Record(world, () => item.Rotation = 1);
        change.Undo(world);
        Assert.Equal(0, item.Rotation);
        item.Rotation = 3;
        Assert.Equal(3, world.FindObject(item.Id)!.Rotation);
    }

    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void MetadataReplayIncludesRegionsLoadedSinceTheEdit(bool foliage)
    {
        using var files = new TempDir();
        string path = files.Sub("metadata-areas");
        RegionCoord west = default, east = new(1, 0);
        var original = new TileWorldDocument { Id = "metadata-areas", PlaneCount = 2 };
        original.GetOrCreateRegion(west);
        original.GetOrCreateRegion(east);
        TileWorldFile.Save(original, path);
        var source = TileWorldSource.Open(path);
        var world = source.Document;
        source.EnsureLoaded(west);
        var change = Record(world, () =>
        {
            if (foliage) world.SetFoliageLayer(Foliage("grass", 7));
            else world.PlaneHeight++;
        });
        source.EnsureLoaded(east);
        if (foliage)
        {
            AssertNamesOnlyTheLayer();
            change.Undo(world);
            AssertNamesOnlyTheLayer();
            change.Redo(world);
            AssertNamesOnlyTheLayer();
            return;
        }
        Assert.Contains(new TileChangedArea(new(east.OriginX, east.OriginZ, TileRegion.Size, TileRegion.Size), 1, false),
            change.Areas(world));

        void AssertNamesOnlyTheLayer()
        {
            Assert.Empty(change.Areas(world));
            var layer = Assert.Single(TileChangeParts.ChangedFoliage(change.Parts!.FoliageBefore, change.Parts.FoliageAfter));
            Assert.Equal((null, "grass"), (layer.Before?.Id, layer.After?.Id));
        }
    }

    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AReplayKeepsBothMarkerInstancesWhenATwinCrossesRegions(bool fail)
    {
        var world = new TileWorldDocument();
        var home = world.GetOrCreateRegion(default);
        var other = world.GetOrCreateRegion(new(1, 0));
        var moved = Marker("moved");
        var stayed = Marker("stayed");
        home.Markers.Add(moved);
        home.Markers.Add(stayed);
        world.SetUnderlay(0, 0, 0, 1);
        var change = Record(world, () =>
        {
            home.Markers.Remove(moved);
            moved.X = other.Coord.OriginX + 1;
            other.Markers.Add(moved);
            world.SetUnderlay(0, 0, 0, 2);
        });
        if (fail)
        {
            TileNativeBlock.FailCreationAfterForTests(0);
            try { Assert.Throws<OutOfMemoryException>(() => change.Undo(world)); }
            finally { TileNativeBlock.FailNextCreationForTests(false); }
            Assert.Same(moved, Assert.Single(other.Markers));
            Assert.Same(stayed, Assert.Single(home.Markers));
            Assert.Equal((ushort)2, world.GetUnderlay(0, 0, 0));
        }
        for (int i = 0; i < 2; i++)
        {
            change.Undo(world);
            Assert.Equal(new[] { moved, stayed }, home.Markers);
            Assert.Empty(other.Markers);
            change.Redo(world);
            Assert.Same(moved, Assert.Single(other.Markers));
            Assert.Same(stayed, Assert.Single(home.Markers));
        }
    }

    [Fact]
    public void ARecordedRemovalOfBothTwinsRestoresBothInOrder()
    {
        var world = new TileWorldDocument();
        var rows = world.GetOrCreateRegion(default).Markers;
        rows.Add(Marker("first"));
        rows.Add(Marker("second"));
        var deletion = Record(world, rows.Clear);
        deletion.Undo(world);
        Assert.Equal(new[] { "first", "second" }, rows.Select(row => row.Tags![0]));
        deletion.Redo(world);
        Assert.Empty(rows);
    }

    [Fact]
    public void AnAddedTwinRecordsTheExistingRowToo()
    {
        var world = new TileWorldDocument();
        var rows = world.GetOrCreateRegion(default).Markers;
        rows.Add(Marker("old"));
        var addition = Record(world, () => rows.Add(Marker("added")));
        rows[0].Tags = ["direct"];
        Assert.Throws<TileWorldException>(() => addition.Undo(world));
        Assert.Equal(new[] { "direct", "added" }, rows.Select(row => row.Tags![0]));
    }

    [Fact]
    public void RedoOfGroupedPlacementsDoesNotReadDetachedObjects()
    {
        var world = new TileWorldDocument();
        var region = world.GetOrCreateRegion(default);
        TileObject[] placed = new TileObject[3];
        var change = Record(world, () =>
        {
            for (int i = 0; i < placed.Length; i++)
                placed[i] = world.AddObject("tree", i, 1, 0, 0, ["placed"]);
        });
        change.Undo(world);
        foreach (var item in placed) item.Tags![0] = "detached";
        change.Redo(world);
        Assert.Equal(placed.Select(item => item.Id), region.Objects.Select(item => item.Id));
        Assert.All(placed, item =>
        {
            var restored = world.FindObject(item.Id)!;
            Assert.NotSame(item, restored);
            Assert.Equal("placed", Assert.Single(restored.Tags!));
        });
    }

    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void TiedRowsKeepTheirOrderAfterTheRegionFileSortsRows(bool remove)
    {
        using var files = new TempDir();
        string path = files.Sub("tied-row-rank");
        var world = new TileWorldDocument { Id = "tied-row-rank" };
        var region = world.GetOrCreateRegion(default);
        region.Markers.Add(new() { Name = "last", X = 20 });
        region.Markers.Add(Marker("a"));
        region.Markers.Add(Marker("b"));
        TileWorldFile.Save(world, path);
        world = TileWorldFile.Load(path);
        region = world.GetRegion(default)!;
        var last = region.Markers[2];
        region.Markers.RemoveAt(2);
        region.Markers.Insert(0, last);
        var first = region.Markers[1];
        var change = Record(world, () =>
        {
            if (remove) region.Markers.Remove(first);
            else first.Tags![0] = "A";
        });
        TileWorldFile.Save(world, path);
        Assert.True(world.Source!.Unload(default));
        region = world.Source.EnsureLoaded(default(RegionCoord))!;
        for (int round = 0; round < 2; round++)
        {
            change.Undo(world);
            Assert.Equal(new[] { "a", "b" }, region.Markers.Where(row => row.Name == "gate").Select(row => row.Tags![0]));
            change.Redo(world);
            Assert.Equal(remove ? ["b"] : new[] { "A", "b" },
                region.Markers.Where(row => row.Name == "gate").Select(row => row.Tags![0]));
        }
    }

    [Fact]
    public void UndoOfAFoliageValueEditKeepsAnInterveningReorder()
    {
        var world = new TileWorldDocument();
        var first = Foliage("first", 7);
        var second = Foliage("second", 8);
        var replacement = Foliage(first.Id, 9);
        world.SetFoliageLayer(first);
        world.SetFoliageLayer(second);
        var change = Record(world, () => world.SetFoliageLayer(replacement));
        world.RemoveFoliageLayer(first.Id);
        world.SetFoliageLayer(replacement);
        change.Undo(world);
        Assert.Equal(new[] { second, first }, world.FoliageLayers);
    }

    [Fact]
    public void UndoOfAFoliageMoveRefusesAnInterveningReorder()
    {
        var world = new TileWorldDocument();
        var first = Foliage("first", 7);
        var second = Foliage("second", 8);
        var third = Foliage("third", 9);
        world.SetFoliageLayer(first);
        world.SetFoliageLayer(second);
        world.SetFoliageLayer(third);
        var change = Record(world, () =>
        {
            world.RemoveFoliageLayer(first.Id);
            world.SetFoliageLayer(first);
        });
        world.RemoveFoliageLayer(third.Id);
        world.SetFoliageLayer(third);
        var refusal = Assert.Throws<TileWorldException>(() => change.Undo(world));
        Assert.Equal(TileWorldRefusal.EditConflict, refusal.Reason);
        Assert.Equal(third.Id, refusal.LayerId);
        Assert.Equal(new[] { second, first, third }, world.FoliageLayers);
    }

    [NativeFact]
    public void ReplayUsesTheNativeFileSpellingAndRestoresAuthoredText()
    {
        const string authored = "tag\uD800";
        const string saved = "tag\uFFFD";
        using var files = new TempDir();
        string path = files.Sub("file-text");
        var world = new TileWorldDocument { Id = "file-text" };
        world.GetOrCreateRegion(default);
        long id = world.AddObject("tree", 1, 1, 0, 0, ["before"]).Id;
        TileWorldFile.Save(world, path);
        world = TileWorldFile.Load(path);
        var change = Record(world, () => world.FindObject(id)!.Tags![0] = authored);
        TileWorldFile.Save(world, path);
        Assert.True(world.Source!.Unload(default));
        Assert.NotNull(world.Source.EnsureLoaded(default(RegionCoord)));
        Assert.Equal(saved, Assert.Single(world.FindObject(id)!.Tags!));
        Assert.True(change.MatchesAfter(world));
        change.Undo(world);
        Assert.Equal("before", Assert.Single(world.FindObject(id)!.Tags!));
        change.Redo(world);
        Assert.Equal(authored, Assert.Single(world.FindObject(id)!.Tags!));
    }

    [NativeFact]
    public void MetadataReplayUsesTheSpellingWrittenToTheManifest()
    {
        const string raw = "raw\uD800";
        const string spelled = "raw\uFFFD";
        using var files = new TempDir();
        string path = files.Sub("metadata-spelling");
        var world = new TileWorldDocument { Id = "metadata-spelling", DisplayName = "before" };
        var change = Record(world, () =>
        {
            world.DisplayName = raw;
            world.SetFoliageLayer(new(raw, 0, 0, 0, 1, 1, 1, [1], 1, 1, 1, 1, 0, [new(raw, 1)]));
            world.SetClearance(new("meshes", waiverTag: raw, rules: [new(raw, [raw], [raw])]));
        });
        TileWorldFile.Save(world, path);
        var loaded = TileWorldFile.Load(path);
        Assert.Equal(spelled, loaded.DisplayName);
        Assert.Equal(spelled, Assert.Single(loaded.FoliageLayers).Id);
        Assert.Equal(spelled, Assert.Single(Assert.Single(loaded.FoliageLayers).Archetypes).Id);
        Assert.Equal(spelled, loaded.Clearance!.WaiverTag);
        world.DisplayName = loaded.DisplayName;
        world.RemoveFoliageLayer(raw);
        world.SetFoliageLayer(Assert.Single(loaded.FoliageLayers));
        world.SetClearance(loaded.Clearance);

        Assert.True(change.MatchesAfter(world));
        change.Undo(world);
        Assert.Equal("before", world.DisplayName);
        Assert.Empty(world.FoliageLayers);
        Assert.Null(world.Clearance);
        change.Redo(world);
        Assert.Equal(raw, world.DisplayName);
        Assert.Equal(raw, Assert.Single(Assert.Single(world.FoliageLayers).Archetypes).Id);
        Assert.Equal(raw, Assert.Single(world.Clearance!.Rules).Name);
    }

    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void WholeRegionReplayAcceptsTheWritersOrderForIllFormedNames(bool sameSpelling)
    {
        string first = sameSpelling ? "\uD801" : "\uE000";
        const string second = "\uD800";
        const string savedFirst = "\uFFFD";
        string savedSecond = sameSpelling ? "\uFFFD" : "\uE000";
        using var files = new TempDir();
        string path = files.Sub("writer-marker-text");
        var world = new TileWorldDocument { Id = "writer-marker-text" };
        RegionCoord key = new(1, 0);
        var initial = world.GetOrCreateRegion(key);
        initial.Markers.Add(new() { Name = first, X = key.OriginX, Tags = ["first"] });
        initial.Markers.Add(new() { Name = second, X = key.OriginX, Tags = ["second"] });
        TileWorldFile.Save(world, path);
        world = TileWorldFile.Load(path);
        var region = world.GetRegion(key)!;
        Assert.Equal(new[] { "second", "first" }, region.Markers.Select(row => row.Tags![0]));
        region.Markers[0].Name = second;
        region.Markers[1].Name = first;
        region.Markers.Reverse();
        var deletion = Record(world, () => world.DeleteRegion(key));
        deletion.Undo(world);
        TileWorldFile.Save(world, path);
        Assert.True(world.Source!.Unload(key));
        var loaded = world.Source.EnsureLoaded(key)!;
        Assert.Equal(new[] { savedFirst, savedSecond }, loaded.Markers.Select(row => row.Name));
        Assert.Equal(new[] { "second", "first" }, loaded.Markers.Select(row => row.Tags![0]));
        deletion.Redo(world);
        Assert.Null(world.GetRegion(key));
        deletion.Undo(world);
        Assert.Equal(new[] { first, second }, world.GetRegion(key)!.Markers.Select(row => row.Name));
    }

    [Fact]
    public void EqualReplacementRowsAreMatchedBeforeMoves()
    {
        var world = new TileWorldDocument();
        var region = world.GetOrCreateRegion(default);
        region.Markers.Add(Marker("a"));
        region.Markers.Add(new() { Name = "gate", X = 2, Tags = ["b"] });
        var change = Record(world, () =>
        {
            region.Markers.Clear();
            region.Markers.Add(new() { Name = "gate", X = 2, Tags = ["b"] });
            region.Markers.Add(Marker("a"));
        });
        Assert.False(change.HasChanges);
        region.Markers[0].Tags![0] = "beside";
        change.Undo(world);
        Assert.Equal("beside", Assert.Single(region.Markers[0].Tags!));
    }

    private static TileMarker Marker(string tag) => new() { Name = "gate", X = 1, Tags = [tag] };
}
