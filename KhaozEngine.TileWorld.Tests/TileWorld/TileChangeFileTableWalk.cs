using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

public sealed partial class TileChangeTableWalkTests
{
    private static readonly RegionCoord Spare = new(2, 0);
    private readonly record struct FileRow(int X, string Tag, bool SharedKey = true);

    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheSavedTablePredictsEditsThatExchangeTiedValuesOrMakeThemEqual(bool exchange)
    {
        using var files = new TempDir();
        string path = files.Sub("tied-values");
        var world = new TileWorldDocument { Id = "tied-values" };
        var region = world.GetOrCreateRegion(Home);
        string[] before = ["east", "west"];
        string[] after = exchange ? ["west", "east"] : ["west", "west"];
        foreach (var tag in before) region.Markers.Add(new() { Name = "gate", X = 1, Tags = [tag] });
        TileWorldFile.Save(world, path);
        world = TileWorldFile.Load(path);
        region = world.GetRegion(Home)!;
        var change = TileWorldChangeTests.Record(world, () =>
        {
            for (int i = 0; i < after.Length; i++) region.Markers[i].Tags = [after[i]];
        });
        TileWorldFile.Save(world, path);
        Assert.True(world.Source!.Unload(Home));
        region = world.Source.EnsureLoaded(Home)!;
        Assert.Equal(after, region.Markers.Select(row => Assert.Single(row.Tags!)));
        change.Undo(world);
        Assert.Equal(before, region.Markers.Select(row => Assert.Single(row.Tags!)));
        change.Redo(world);
        Assert.Equal(after, region.Markers.Select(row => Assert.Single(row.Tags!)));
    }

    [NativeTheory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void TheFileTablePredictsUnloadedMembershipAndTheNumberAndOrderOfTiedRows(bool markers, bool copyFromAnotherFile)
    {
        using var files = new TempDir();
        string path = files.Sub("file-table");
        var table = new Dictionary<RegionCoord, List<FileRow>>
        {
            [Home] = [new(1, "a"), new(1, "b"), new(9, "distinct", false)],
            [East] = [],
            [Spare] = copyFromAnotherFile ? [new(Spare.OriginX + 1, "original")] : [],
        };
        int brought = table.Values.SelectMany(rows => rows).Count(row => row.SharedKey);
        var world = new TileWorldDocument { Id = "file-table" };
        foreach (var (region, rows) in table)
        {
            world.GetOrCreateRegion(region);
            foreach (var row in rows) Add(region, row);
        }
        world.RebuildObjectIndex();
        TileWorldFile.Save(world, path);
        var source = TileWorldSource.Open(path);
        world = source.Document;
        var loaded = new HashSet<RegionCoord>();

        using (var edit = TileWorldStep.Begin(world))
        {
            Assert.True(table.ContainsKey(East));
            Assert.DoesNotContain(East, loaded);
            Assert.True(world.DeleteRegion(East));
            world.GetOrCreateRegion(East);
            var refusal = Assert.Throws<TileWorldException>(() => edit.Record());
            Assert.Equal((TileWorldRefusal.RegionNotLoaded, East), (refusal.Reason, refusal.Region));
        }
        Verify();
        Load(Home);
        Load(East);
        Load(Spare);
        var original = table[Home];
        var distinct = original[2];
        original.RemoveAt(2);
        original.Insert(0, distinct);
        var home = world.GetRegion(Home)!;
        if (markers) MoveLastToFront(home.Markers);
        else MoveLastToFront(home.Objects);
        FileRow removed = original[1];
        FileRow[] tiedBefore = original.Where(row => row.SharedKey && row.X == removed.X).ToArray();
        var change = TileWorldChangeTests.Record(world, () => Remove(Home, removed));
        Assert.True(change.HasChanges);

        var added = new FileRow(East.OriginX + 1, "direct");
        Add(East, added);
        table[East].Add(added);
        SaveAndUnload(East, Home);
        Load(Home);
        TryRestore();
        Load(East);
        if (copyFromAnotherFile) SaveAndUnload(Spare);
        TryRestore();
        Remove(East, added);
        SaveAndUnload(East);
        TryRestore();

        SaveAndUnload(Home);
        var unloaded = Assert.Throws<TileWorldException>(() => change.Redo(world));
        Assert.Equal((TileWorldRefusal.RegionNotLoaded, Home), (unloaded.Reason, unloaded.Region));
        Verify();
        Load(Home);
        table[Home].Remove(removed);
        change.Redo(world);
        Verify();
        TryRestore();

        void TryRestore()
        {
            int projectedCopies = 1 + table.Values.SelectMany(rows => rows).Count(row => row.SharedKey);
            if (projectedCopies > Math.Max(1, brought))
            {
                var conflict = Assert.Throws<TileWorldException>(() => change.Undo(world));
                Assert.Equal(TileWorldRefusal.EditConflict, conflict.Reason);
                var occupied = !loaded.Contains(Spare) && copyFromAnotherFile ? Spare : East;
                Assert.Equal(occupied, conflict.Region);
                if (markers) Assert.Equal("gate", conflict.MarkerName);
                else Assert.Equal(19L, conflict.ObjectId);
            }
            else
            {
                var rows = table[Home];
                int slot = rows.FindIndex(row => row.SharedKey && row.X == removed.X);
                rows[slot] = tiedBefore[0];
                rows.Add(tiedBefore[1]);
                change.Undo(world);
            }
            Verify();
        }

        void Add(RegionCoord key, FileRow row)
        {
            var region = world.GetRegion(key)!;
            if (markers)
                region.Markers.Add(new() { Name = row.SharedKey ? "gate" : "other", X = row.X, Tags = [row.Tag] });
            else
                region.Objects.Add(new() { Id = row.SharedKey ? 19 : 30, ArchetypeId = "tree", X = row.X, Tags = [row.Tag] });
        }

        void Remove(RegionCoord key, FileRow row)
        {
            var region = world.GetRegion(key)!;
            int index = table[key].IndexOf(row);
            Assert.True(index >= 0);
            if (markers) region.Markers.RemoveAt(index);
            else region.Objects.RemoveAt(index);
            table[key].RemoveAt(index);
        }

        void Load(RegionCoord key)
        {
            Assert.True(loaded.Add(key));
            Assert.NotNull(source.EnsureLoaded(key));
            Verify();
        }

        void SaveAndUnload(params RegionCoord[] keys)
        {
            TileWorldFile.Save(world, path);
            foreach (var key in keys)
            {
                Assert.True(loaded.Remove(key));
                Assert.True(source.Unload(key));
                table[key] = table[key].OrderBy(row => row.X).ToList();
            }
            Verify();
        }

        void Verify()
        {
            Assert.Equal(table.Count, source.KnownRegions.Count);
            Assert.Equal(loaded.Count, world.Regions.Count);
            foreach (var (key, rows) in table)
            {
                Assert.True(source.IsKnown(key));
                var region = world.GetRegion(key);
                if (!loaded.Contains(key)) { Assert.Null(region); continue; }
                Assert.NotNull(region);
                var read = markers
                    ? region.Markers.Select(row => new FileRow(row.X, Assert.Single(row.Tags!), row.Name == "gate"))
                    : region.Objects.Select(row => new FileRow(row.X, Assert.Single(row.Tags!), row.Id == 19));
                Assert.Equal(rows, read);
            }
        }
    }

    [NativeFact]
    public void TheFloorTablePredictsFixedAndFollowingReplay()
    {
        var world = new TileWorldDocument { PlaneCount = 2 };
        var region = world.GetOrCreateRegion(Home);
        const int x = 3, z = 4;
        short ground = 0;
        short? fixedFloor = null;
        short authored = (short)(world.PlaneHeightCm + 10);
        var fix = TileWorldChangeTests.Record(world, () => world.SetCornerHeightCm(x, z, 1, authored));
        Assert.True(fix.HasChanges);
        fixedFloor = authored;
        Check();
        fix.Undo(world);
        fixedFloor = null;
        Check();
        ground = 1;
        world.SetCornerHeightCm(x, z, 0, ground);
        var refusal = Assert.Throws<TileWorldException>(() => fix.Redo(world));
        Assert.Equal(TileWorldRefusal.EditConflict, refusal.Reason);
        Assert.Equal(Home, refusal.Region);
        Assert.Equal(new TileCoord(x, z, 1), refusal.Tile);
        Assert.Equal("heights", refusal.LayerName);
        Check();
        ground = 0;
        world.SetCornerHeightCm(x, z, 0, ground);
        fix.Redo(world);
        fixedFloor = authored;
        Check();
        ground = 2;
        world.SetCornerHeightCm(x, z, 0, ground);
        Check();

        void Check()
        {
            Assert.Equal(fixedFloor.HasValue, region.Plane(1).Heights is not null);
            Assert.Equal(fixedFloor ?? ground + world.PlaneHeightCm, world.CornerHeightCm(x, z, 1));
        }
    }

    private static void MoveLastToFront<T>(TileList<T> rows) where T : class
    {
        T last = rows[^1];
        rows.RemoveAt(rows.Count - 1);
        rows.Insert(0, last);
    }
}
