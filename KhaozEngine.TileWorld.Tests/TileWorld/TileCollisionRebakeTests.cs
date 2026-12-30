using System;
using System.Linq;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

public sealed class TileCollisionRebakeTests
{
    [Theory]
    [InlineData("allocate")]
    [InlineData("remove")]
    [InlineData("add-flags")]
    [InlineData("clear")]
    [InlineData("rebake")]
    public void A_held_map_refuses_public_writes(string entryPoint)
    {
        var doc = new TileWorldDocument { PlaneCount = 1 };
        var map = new TileCollisionMap(1);
        var catalogs = TileWorldCatalogs.Greybox();
        RegionCoord home = default, other = new(1, 0);
        map.EnsureRegion(home);
        map.Hold(true);
        Action write = entryPoint switch
        {
            "allocate" => () => map.EnsureRegion(other),
            "remove" => () => map.RemoveRegion(home),
            "add-flags" => () => map.Or(4, 4, 0, TileCollisionFlags.Blocked),
            "clear" => () => map.Clear(home.Rect, 0),
            "rebake" => () => TileCollisionBaker.Rebake(map, doc, catalogs, home.Rect, 0),
            _ => throw new ArgumentOutOfRangeException(nameof(entryPoint)),
        };

        var refusal = Assert.Throws<TileWorldException>(write);
        Assert.Equal(TileWorldRefusal.StepRunning, refusal.Reason);
        Assert.Equal(home, Assert.Single(map.Regions));
        Assert.Equal(TileCollisionFlags.None, map.Get(4, 4, 0));
        map.Hold(false);
        write();
    }

    [Fact]
    public void A_failed_rebake_keeps_flags_and_region_storage()
    {
        RegionCoord keep = default, stale = new(1, 0);
        TileWorldDocument doc = TileWorldTestData.FlatWorld(1, keep, stale);
        var catalogs = TileWorldCatalogs.Greybox();
        TileCollisionMap map = TileCollisionBaker.Bake(doc, catalogs);
        doc.SetSettings(4, 4, 0, TileSettings.Blocked);
        doc.DeleteRegion(stale);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            TileBakeAdapter.Stage(doc, catalogs, map, [(new(4, 4, 1, 1), 0), (stale.Rect, 1)])?.Dispose());

        Assert.Equal(TileCollisionFlags.None, map.Get(4, 4, 0));
        Assert.Contains(stale, map.Regions);
    }

    [Theory]
    [InlineData("a negative side", 1)]
    [InlineData("a negative side of a turned object", 1)]
    [InlineData("a side as long as an int", int.MaxValue)]
    [InlineData("an area at the end of an int", 1)]
    public void A_rebake_whose_tiles_do_not_fit_names_the_growth_and_keeps_the_flag_of_a_game(string cause, int growth)
    {
        TileWorldDocument doc = TileWorldTestData.FlatWorld(1, new RegionCoord(-1, 0));
        var catalogs = TileWorldTestData.EditingCatalogs();
        bool turned = cause == "a negative side of a turned object";
        doc.AddObject("tree", -50, 10, 0, turned ? 1 : 0);
        var map = TileCollisionBaker.Bake(doc, catalogs);
        map.Or(-10, 10, 0, TileCollisionFlags.ProjectileBlocked);
        TileObjectArchetype tree = catalogs.Archetype("tree")!;
        if (cause == "a negative side") tree.SizeX = int.MinValue;
        if (turned) tree.SizeZ = int.MinValue;
        if (cause == "a side as long as an int") tree.SizeX = int.MaxValue;
        TileRect dirty = new(cause == "an area at the end of an int" ? int.MinValue : -10, 10, 1, 1);

        var refusal = Assert.Throws<ArgumentOutOfRangeException>(() => TileCollisionBaker.Rebake(map, doc, catalogs, dirty, 0));

        Assert.Equal(("n", (object)growth), (refusal.ParamName, refusal.ActualValue));
        Assert.Equal(TileCollisionFlags.ProjectileBlocked, map.Get(-10, 10, 0));
    }

    /// <summary>A lookup and a walk each read one such state, so a writer on another thread cannot mix two of them.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_reader_keeps_the_regions_it_began_with_while_a_writer_changes_them(bool byRebake)
    {
        RegionCoord dropped = default, kept = new(1, 0), added = new(2, 0);
        var catalogs = TileWorldTestData.EditingCatalogs();
        var map = TileCollisionBaker.Bake(TileWorldTestData.FlatWorld(1, dropped, kept), catalogs);
        var regions = map.Regions;
        TileCollisionRegions before = map.Held;
        using var walk = regions.GetEnumerator();
        Assert.True(walk.MoveNext());

        if (byRebake)
        {
            using var edit = TileBakeAdapter.Stage(TileWorldTestData.FlatWorld(1, kept, added), catalogs, map,
                [(dropped.Rect, 0), (added.Rect, 0)])!;
            Assert.Same(before, map.Held);
            edit.Exchange();
            Assert.Equal([added, kept], regions);
            edit.Exchange();
            Assert.Same(before, map.Held);
        }
        else
        {
            map.RemoveRegion(dropped);
            map.EnsureRegion(added);
            Assert.Equal([added, kept], regions);
            Assert.Equal(2, regions.Count);
        }

        Assert.True(walk.MoveNext());
        Assert.Equal(kept, walk.Current);
        Assert.False(walk.MoveNext());
        Assert.NotNull(before.Block(dropped));
        Assert.Null(before.Block(added));
    }

    [Theory]
    [InlineData("same regions")]
    [InlineData("changed regions")]
    [InlineData("object outside its region")]
    [Trait("Issue", "2445")]
    public void Many_areas_together_match_one_rebake_after_the_other_and_keep_the_flags_between_them(string world)
    {
        bool changeStorage = world == "changed regions";
        RegionCoord home = default, stale = new(-1, 0), added = new(1, 0), outside = new(2, 0), beyond = new(3, 0);
        RegionCoord[] occupied = changeStorage ? [stale, home, outside, beyond] : [home, added, outside, beyond];
        TileWorldDocument doc = TileWorldTestData.FlatWorld(2, occupied);
        var catalogs = TileWorldTestData.EditingCatalogs();
        var map = TileCollisionBaker.Bake(doc, catalogs);
        var expected = TileCollisionBaker.Bake(doc, catalogs);
        map.Or(135, 14, 1, TileCollisionFlags.ProjectileBlocked);
        expected.Or(135, 14, 1, TileCollisionFlags.ProjectileBlocked);
        if (changeStorage)
        {
            doc.GetOrCreateRegion(added);
            doc.DeleteRegion(stale);
        }
        doc.SetUnderlay(added.OriginX, 10, 0, 1);
        doc.AddObject("beam", 63, 10, 0, 0);
        doc.AddObject("wall", 127, 16, 0, 2);
        doc.AddObject("wall", beyond.OriginX, 40, 1, 0);
        TileObject tree = doc.AddObject("tree", 20, 50, 0, 0);
        if (world == "object outside its region") tree.X = 150;
        doc.SetSettings(13, 14, 1, TileSettings.Blocked);
        (TileRect Rect, int Plane)[] areas =
        [
            (home.Rect, 0), (added.Rect, 0), (home.Rect, 1), (new(140, 14, 1, 1), 1), (new(190, 40, 1, 1), 1), (new(150, 50, 1, 1), 0),
            .. Enumerable.Range(0, 128).Select(i => (new TileRect(8 + i % 48, 22 + i / 48, 1, 1), 0)),
        ];

        using var edit = TileBakeAdapter.Stage(doc, catalogs, map, areas);
        Assert.Equal(occupied, map.Regions.ToArray());
        edit!.Exchange();
        foreach (var (rect, plane) in areas) TileCollisionBaker.Rebake(expected, doc, catalogs, rect, plane);

        Assert.True(map.Get(135, 14, 1).HasFlag(TileCollisionFlags.ProjectileBlocked));
        Assert.Equal(expected.Regions.ToArray(), map.Regions.ToArray());
        foreach (var region in expected.Regions)
        {
            using var expectedFlags = new TileCollisionFlagsView(expected.Block(region));
            using var actualFlags = new TileCollisionFlagsView(map.Block(region));
            Assert.Equal(expectedFlags.Values.ToArray(), actualFlags.Values.ToArray());
        }
    }

    [Theory]
    [InlineData(false, TileCollisionFlags.None)]
    [InlineData(true, TileCollisionFlags.Blocked)]
    [Trait("Issue", "2445")]
    public void An_object_reapplied_outside_the_dirty_tiles_requires_storage_at_that_point(
        bool addBeforeReapplying, TileCollisionFlags acrossSeam)
    {
        TileWorldDocument doc = TileWorldTestData.FlatWorld(1);
        var catalogs = TileWorldTestData.EditingCatalogs();
        var map = TileCollisionBaker.Bake(doc, catalogs);
        doc.GetOrCreateRegion(new(1, 0));
        doc.SetUnderlay(64, 10, 0, 1);
        doc.AddObject("beam", 62, 10, 0, 0);
        (TileRect Rect, int Plane)[] areas = [(new(61, 10, 1, 1), 0), (new(75, 10, 1, 1), 0)];
        if (addBeforeReapplying) Array.Reverse(areas);

        using var edit = TileBakeAdapter.Stage(doc, catalogs, map,
            [.. areas, .. Enumerable.Range(0, 64).Select(i => (new TileRect(8 + i % 32, 22 + i / 32, 1, 1), 0))]);
        edit!.Exchange();

        Assert.True(map.HasRegion(new(1, 0)));
        Assert.Equal(TileCollisionFlags.Blocked, map.Get(62, 10, 0));
        Assert.Equal(acrossSeam, map.Get(64, 10, 0));
    }

    [Fact]
    [Trait("Issue", "2445")]
    public void Joined_areas_keep_an_object_that_spans_more_regions_than_they_dirtied()
    {
        TileWorldDocument doc = TileWorldTestData.FlatWorld(1, default, new(1, 0), new(0, 1), new(1, 1));
        var catalogs = TileWorldTestData.EditingCatalogs();
        doc.AddObject("hall", 63, 63, 0, 0);
        var map = TileCollisionBaker.Bake(doc, catalogs);
        (TileRect Rect, int Plane)[] areas =
            [(new(65, 65, 1, 1), 0), .. Enumerable.Range(0, 128).Select(i => (new TileRect(8 + i % 48, 22 + i / 48, 1, 1), 0))];

        // The bake already holds the object, so there is an edit only when the areas lose it.
        using var edit = TileBakeAdapter.Stage(doc, catalogs, map, areas);
        edit?.Exchange();

        Assert.Equal(TileCollisionFlags.Blocked, map.Get(64, 64, 0));
        Assert.Equal(TileCollisionFlags.None, map.Get(65, 65, 0));
    }
}
