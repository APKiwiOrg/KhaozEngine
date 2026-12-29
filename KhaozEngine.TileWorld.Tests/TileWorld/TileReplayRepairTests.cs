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
    public void UndoOfATiedRowValueEditKeepsAnInterveningReorder()
    {
        var world = new TileWorldDocument();
        var region = world.GetOrCreateRegion(default);
        var first = Marker("a");
        region.Markers.Add(first);
        region.Markers.Add(Marker("b"));
        var change = Record(world, () => first.Tags![0] = "A");
        region.Markers.Reverse();
        change.Undo(world);
        Assert.Equal(new[] { "b", "a" }, region.Markers.Select(row => row.Tags![0]));
    }

    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void TiedRowsKeepTheirRankAfterTheRegionFileSortsRows(bool remove)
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
