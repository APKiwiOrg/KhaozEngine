using System;
using System.Linq;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

public sealed class TileCollisionDraftTests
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
        TileCollisionMapHold.Hold(map, true);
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
        TileCollisionMapHold.Hold(map, false);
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

        using var mirror = map.StartNativeMirror();
        using var old = TileMapMirror.Read(map);
        var draft = new TileCollisionDraft(map, [(new(4, 4, 1, 1), 0), (stale.Rect, 1)]);
        Assert.Throws<ArgumentOutOfRangeException>(() => draft.Rebake(doc, catalogs));

        Assert.Equal(TileCollisionFlags.None, map.Get(4, 4, 0));
        Assert.Contains(stale, map.Regions);
        using var current = TileMapMirror.Read(map);
        Assert.True(current.SharesPublicationForTests(old));
    }

    [Theory]
    [InlineData("same regions", true)]
    [InlineData("changed regions", false)]
    [InlineData("object outside its region", false)]
    [Trait("Issue", "2445")]
    public void Install_matches_a_live_rebake_across_planes_and_preserves_flags_between_areas(string world, bool joinsAreas)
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

        bool joined = TileCollisionUnion.TryRebake(new(map), doc, catalogs, areas);
        var draft = new TileCollisionDraft(map, areas);
        draft.Rebake(doc, catalogs);
        draft.Reserve();
        Assert.Equal(occupied, map.Regions.ToArray());
        draft.Install();
        foreach (var (rect, plane) in areas) TileCollisionBaker.Rebake(expected, doc, catalogs, rect, plane);

        Assert.True(map.Get(135, 14, 1).HasFlag(TileCollisionFlags.ProjectileBlocked));
        Assert.Equal(expected.Regions.ToArray(), map.Regions.ToArray());
        foreach (var region in expected.Regions)
        {
            using var expectedFlags = new TileCollisionFlagsView(expected.Block(region));
            using var actualFlags = new TileCollisionFlagsView(map.Block(region));
            Assert.Equal(expectedFlags.Values.ToArray(), actualFlags.Values.ToArray());
        }
        Assert.Equal(joinsAreas, joined);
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

        var draft = new TileCollisionDraft(map,
            [.. areas, .. Enumerable.Range(0, 64).Select(i => (new TileRect(8 + i % 32, 22 + i / 32, 1, 1), 0))]);
        draft.Rebake(doc, catalogs);
        draft.Reserve();
        draft.Install();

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

        Assert.True(TileCollisionUnion.TryRebake(map, doc, catalogs, areas));

        Assert.Equal(TileCollisionFlags.Blocked, map.Get(64, 64, 0));
        Assert.Equal(TileCollisionFlags.None, map.Get(65, 65, 0));
    }

    [Fact]
    public void The_first_mirror_read_can_come_between_reservation_and_installation()
    {
        TileWorldDocument doc = TileWorldTestData.FlatWorld(1);
        var catalogs = TileWorldCatalogs.Greybox();
        var map = TileCollisionBaker.Bake(doc, catalogs);
        doc.SetSettings(4, 4, 0, TileSettings.Blocked);
        var draft = new TileCollisionDraft(map, [(new(4, 4, 1, 1), 0)]);
        draft.Rebake(doc, catalogs);
        draft.Reserve();
        using var mirror = map.StartNativeMirror();
        using var before = TileMapMirror.Read(map);
        draft.Install();
        using var after = TileMapMirror.Read(map);

        Assert.NotEqual(before.Generation, after.Generation);
        Assert.Equal(TileCollisionFlags.None, before.Copy().Get(4, 4, 0));
        Assert.Equal(TileCollisionFlags.Blocked, after.Copy().Get(4, 4, 0));
    }
}
