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
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Issue", "2445")]
    public void Install_matches_a_live_rebake_across_planes_and_preserves_flags_between_areas(bool changeStorage)
    {
        RegionCoord home = default, stale = new(-1, 0), added = new(1, 0), outside = new(2, 0);
        RegionCoord[] occupied = changeStorage ? [stale, home, outside] : [home, added, outside];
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
        doc.SetSettings(13, 14, 1, TileSettings.Blocked);
        (TileRect Rect, int Plane)[] areas =
        [
            (home.Rect, 0), (added.Rect, 0), (home.Rect, 1), (new(140, 14, 1, 1), 1),
            .. Enumerable.Range(8, 48).Select(x => (new TileRect(x, 22, 1, 1), 0)),
        ];

        var draft = new TileCollisionDraft(map, areas);
        draft.Rebake(doc, catalogs);
        draft.Reserve();
        Assert.Equal(occupied, map.Regions.ToArray());
        draft.Install();
        foreach (var (rect, plane) in areas) TileCollisionBaker.Rebake(expected, doc, catalogs, rect, plane);

        Assert.True(map.Get(135, 14, 1).HasFlag(TileCollisionFlags.ProjectileBlocked));
        Assert.Equal(expected.Regions.ToArray(), map.Regions.ToArray());
        foreach (var region in expected.Regions)
            for (int plane = 0; plane < expected.PlaneCount; plane++)
                Assert.Equal(expected.Planes(region)![plane], map.Planes(region)![plane]);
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
            [.. areas, .. Enumerable.Range(20, 12).Select(x => (new TileRect(x, 22, 1, 1), 0))]);
        draft.Rebake(doc, catalogs);
        draft.Reserve();
        draft.Install();

        Assert.Equal(TileCollisionFlags.Blocked, map.Get(62, 10, 0));
        Assert.Equal(acrossSeam, map.Get(64, 10, 0));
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
