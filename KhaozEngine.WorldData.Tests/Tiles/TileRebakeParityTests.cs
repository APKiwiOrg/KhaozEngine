using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_tiles_action;
using static KhaozEngine.Native.Interop.khaoz_tiles_outcome_field;
using static KhaozEngine.Native.Interop.khaoz_tiles_outcome_kind;
using static KhaozEngine.Native.Interop.khaoz_tiles_outcome_parameter;
using static KhaozEngine.Tests.WorldData.TileBakeParityTests;
using static KhaozEngine.Tests.WorldData.TileMapParityTests;
using static KhaozEngine.Tests.WorldData.TileProductFixture;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Rebakes borrowed maps natively, runs the shipping TileCollisionBaker on copies of them, and replays the rebake steps.</summary>
public sealed class TileRebakeParityTests
{
    private const int Size = TileRegion.Size, TileCount = TileRegion.TileCount;
    private const ushort Custom = 0x4000;

    [NativeFact]
    public void RebakeTouchesOnlyTheRequestedPlaneOfExistingKeys()
    {
        TileCoord dirty = new(1, 10, 0), under = new(1, 10, 1), restored = new(0, 10, 0), outside = new(-4, 10, 0);
        var document = new TileWorldDocument { PlaneCount = 2 };
        var catalogs = Catalogs();
        catalogs.Archetypes["oak"].SizeX = 4;
        foreach (int rx in (int[])[0, -1])
            foreach (var plane in document.GetOrCreateRegion(new(rx, 0)).Planes)
                plane.UnderlayOrAlloc().Fill((ushort)9);
        document.AddObject("oak", -3, 10, 0, rotation: 0);
        using var worldLifetime = TileVersionReads.Open(document);
        using var read = Read(document, catalogs);

        TileCollisionMap custom = TileCollisionBaker.Bake(document, catalogs), matched = TileCollisionBaker.Bake(document, catalogs);
        foreach (var tile in (TileCoord[])[dirty, under, restored, outside]) custom.Or(tile.X, tile.Z, tile.Plane, (TileCollisionFlags)Custom);
        using var customMirror = custom.StartNativeMirror();
        using var prior = TileMapMirror.Read(custom);
        var copy = Compare(read, prior, custom, new(dirty.X, dirty.Z, 1, 1), dirty.Plane, document, catalogs);
        ushort[] flags = [.. ((TileCoord[])[dirty, under, restored, outside]).Select(copy.Map.At)];
        Assert.Equal([0, Custom, (ushort)TileCollisionFlags.Blocked, Custom], flags);
        Assert.Empty(copy.Operations);

        document.SetSettings(dirty.X, dirty.Z, 0, TileSettings.Blocked);
        document.MoveObject(document.AllObjects().Single().Id, 0, 11, 0);
        using var matchedMirror = matched.StartNativeMirror();
        using var start = TileMapMirror.Read(matched);
        using var edited = Read(document, catalogs);
        var rebaked = Compare(edited, start, matched, new(-3, 10, 7, 2), 0, document, catalogs);
        using var full = new Baked(Bake(edited, out _));
        AssertRows(full.Copy().Map, rebaked.Map);
        Assert.Equal(1 + 4, rebaked.Map.Flags.Count(bits => bits != 0));
    }

    [NativeFact]
    public void EveryRebakeAlongTheSeamsMatchesTheLiveOne()
    {
        var document = Seams(out var catalogs);
        using var worldLifetime = TileVersionReads.Open(document);
        using var read = Read(document, catalogs);
        var map = TileCollisionBaker.Bake(document, catalogs);
        foreach (var region in document.Regions.Keys)
            for (int tile = 0; tile < TileCount; tile++)
                map.Or(region.OriginX + tile % Size, region.OriginZ + tile / Size, tile / 7 % 2, (TileCollisionFlags)(0x0200 << tile % 7));
        map.RemoveRegion(new(-1, 0));
        map.EnsureRegion(new(1, 0));
        using var mapMirror = map.StartNativeMirror();
        using var prior = TileMapMirror.Read(map);

        var operations = new HashSet<Operation>();
        foreach (var (width, height) in ((int, int)[])[(1, 1), (3, 2), (70, 5)])
            foreach (int x in (int[])[-66, -64, -2, 0, 30, 62])
                foreach (int z in (int[])[-65, -2, 0, 63])
                    for (int plane = 0; plane < 2; plane++)
                        operations.UnionWith(Compare(read, prior, map, new(x, z, width, height), plane, document, catalogs).Operations);
        Operation[] seen = [.. operations.OrderBy(change => change.Action)];
        Assert.Equal([new(KHAOZ_TILES_REMOVE, new(1, 0)), new(KHAOZ_TILES_UPSERT, new(-1, 0))], seen);
    }

    /// <summary>A live map can hold a free slot that no copy of it shows, so only the operations give its order.</summary>
    [NativeFact]
    public void ReplayedOperationsGiveTheLiveOrderThroughAnEarlierFreeSlot()
    {
        RegionCoord first = new(5, 5), stale = new(1, 0), added = default, last = new(0, -1);
        var document = new TileWorldDocument { PlaneCount = 1 };
        foreach (var region in (RegionCoord[])[last, added]) document.GetOrCreateRegion(region);
        var catalogs = Catalogs();
        using var worldLifetime = TileVersionReads.Open(document);
        using var read = Read(document, catalogs);
        TileCollisionMap map = Holed(), live = Holed(), replayed = Holed();
        using var mapMirror = map.StartNativeMirror();
        using var prior = TileMapMirror.Read(map);

        TileRect dirty = new(Size - 1, 0, 1, 1);
        TileCollisionBaker.Rebake(live, document, catalogs, dirty, 0);
        Assert.Equal([added, last, first], live.Regions);
        using var result = new Baked(Rebake(read, prior, dirty, 0, out _));
        var copy = result.Copy();
        Assert.Equal([last, first, added], copy.Map.Keys);
        Assert.Equal([new(KHAOZ_TILES_REMOVE, stale), new(KHAOZ_TILES_UPSERT, last), new(KHAOZ_TILES_UPSERT, added)], copy.Operations);
        Apply(replayed, copy.Operations);
        Assert.Equal(live.Regions, replayed.Regions);
        foreach (var region in live.Regions) Assert.Equal(Flags(Capture(live), region), Flags(copy.Map, region));

        TileCollisionMap Holed()
        {
            var holed = new TileCollisionMap(1);
            foreach (var region in (RegionCoord[])[new(9, 9), stale, first]) holed.EnsureRegion(region);
            holed.RemoveRegion(new(9, 9));
            return holed;
        }

        static ushort[] Flags(MapRows rows, RegionCoord region) => rows.Flags[(Array.IndexOf(rows.Keys, region) * TileCount)..][..TileCount];
    }

    [NativeFact]
    public void FailedRebakesKeepThePriorMapThatTheLiveOneHasHalfChanged()
    {
        const int far = int.MinValue;
        RegionCoord home = default, west = new(far / Size, 0);
        var untouched = Changed(home, new(1, 0), []);
        var cleared = Changed(west, new(west.Rx, -1), [0, 1, 2, Size, Size + 1, Size + 2]);
        Fails(16307, new(Size - 1, 5, 1, 1), 2, KHAOZ_TILES_PARAMETER_PLANE, untouched);
        Fails(16307, new(Size - 1, 5, 1, 1), -1, KHAOZ_TILES_PARAMETER_PLANE, untouched);
        Fails(16308, new(far + 1, 0, 1, 1), 0, KHAOZ_TILES_PARAMETER_N, cleared);

        // One region left, one dropped, and the cleared tiles of the first plane.
        static BakedRows Changed(RegionCoord left, RegionCoord dropped, int[] open)
        {
            var flags = new ushort[2 * TileCount];
            Array.Fill(flags, (ushort)0x0100, 0, TileCount);
            Array.Fill(flags, (ushort)0x0200, TileCount, TileCount);
            foreach (int tile in open) flags[tile] = 0;
            return new(new(2, [left], flags), [new(KHAOZ_TILES_REMOVE, dropped)]);
        }

        static void Fails(uint step, TileRect dirty, int plane, khaoz_tiles_outcome_parameter parameter, BakedRows halfChanged)
        {
            var command = RebakeOracle.Cases().Single(row => row.Step == step);
            int at = 1;
            var scene = Assert.Single(BakeOracle.Scenes(command, ref at));
            var stored = Assert.Single(RebakeOracle.ReadPriors(command, ref at));
            RebakeOracle.Rebaked(scene, stored, new(0, dirty.X, dirty.Z, dirty.Width, dirty.Height, plane), out var reached);
            Assert.Equal(reached, Rows(halfChanged));

            var document = new TileWorldDocument();
            var catalogs = TileBakeParityTests.Apply(document, new(), scene);
            using var worldLifetime = TileVersionReads.Open(document);
            using var read = Read(document, catalogs);
            TileCollisionMap map = Live(stored), live = Live(stored);
            using var mapMirror = map.StartNativeMirror();
            using var prior = TileMapMirror.Read(map);
            var regions = map.Regions;
            RegionCoord[] keys = [.. regions];
            var rows = Capture(map);

            Assert.Equal(0UL, Rebake(read, prior, dirty, plane, out var outcome));
            Assert.Equal(new TileProductOutcome(KHAOZ_TILES_OUTCOME_ARGUMENT_OUT_OF_RANGE, parameter, KHAOZ_TILES_OUTCOME_FIELD_NONE)
            { Plane = parameter == KHAOZ_TILES_PARAMETER_PLANE ? plane : null }, TileProductOutcome.Read(outcome));
            AssertSameFailure(() => TileCollisionBaker.Rebake(live, document, catalogs, dirty, plane), outcome);
            AssertRows(halfChanged.Map, Capture(live));

            Assert.Equal(keys, regions);
            AssertRows(rows, Capture(map));
            AssertRows(rows, Capture(prior.Copy()));
            using var again = TileMapMirror.Read(map);
            Assert.True(again.SharesPublicationForTests(prior));
            Assert.Equal(1UL, again.Generation);
        }
    }

    internal static TileRowFrame Replay(TileCommand command)
    {
        Assert.Equal(RebakeOracle.RebakeOperation, command.Word(0));
        int at = 1;
        var scenes = BakeOracle.Scenes(command, ref at);
        TileCollisionMap[] maps = [.. RebakeOracle.ReadPriors(command, ref at).Select(Live)];
        MapRows[] rows = [.. maps.Select(Capture)];
        var catalogs = new TileWorldCatalogs();
        try
        {
            var frame = TileWorldReplay.Run(command, scenes, (document, scene) => catalogs = TileBakeParityTests.Apply(document, catalogs, scene),
                (in read, live) => Answer(read, command, at, maps, live, catalogs), () => catalogs);
            foreach (var (map, before) in maps.Zip(rows))
            {
                AssertRows(before, Capture(map));
                using var prior = TileMapMirror.Read(map);
                Assert.Equal(1UL, prior.Generation);
                AssertRows(before, Capture(prior.Copy()));
            }
            return frame;
        }
        finally
        {
            foreach (var map in maps) map.NativeMirror?.Dispose();
        }
    }

    private static List<TileRow[]> Answer(in TileVersionHold read, TileCommand command, int at, TileCollisionMap[] maps,
        TileWorldDocument? live, TileWorldCatalogs catalogs)
    {
        var rows = new List<TileRow[]>();
        while (at < command.Payload.Length / sizeof(uint))
        {
            var (index, x, z, width, height, plane) = RebakeOracle.ReadQuery(command, ref at);
            var map = maps[index];
            TileRect dirty = new(x, z, width, height);
            using var prior = TileMapMirror.Read(map);
            ulong token = Rebake(read, prior, dirty, plane, out var outcome);
            if (TileProductOutcome.Read(outcome).ToException() is { } error)
            {
                if (live is not null) AssertSameFailure(() => TileCollisionBaker.Rebake(Twin(map), live, catalogs, dirty, plane), outcome);
                rows.Add(TileOutcomeRows.Failure(error));
                continue;
            }
            using var result = new Baked(token);
            var copy = result.Copy();
            if (live is not null) AssertLive(map, copy, dirty, plane, live, catalogs);
            rows.Add([.. Rows(copy)]);
        }
        return rows;
    }

    /// <summary>One native rebake, compared with the live one on a copy of the same map.</summary>
    private static BakedRows Compare(in TileVersionHold read, in TileMapRead prior, TileCollisionMap map, TileRect dirty, int plane,
        TileWorldDocument document, TileWorldCatalogs catalogs)
    {
        using var result = new Baked(Rebake(read, prior, dirty, plane, out var outcome));
        Assert.Equal(default, outcome);
        var copy = result.Copy();
        AssertLive(map, copy, dirty, plane, document, catalogs);
        return copy;
    }

    internal static void AssertLive(TileCollisionMap map, BakedRows copy, TileRect dirty, int plane, TileWorldDocument document, TileWorldCatalogs catalogs)
    {
        TileCollisionMap live = Twin(map), replayed = Twin(map);
        TileCollisionBaker.Rebake(live, document, catalogs, dirty, plane);
        AssertRows(Capture(live), copy.Map);
        AssertRows(TileFrozenCollision.Rebake(Capture(map), document, catalogs, (dirty, plane)), copy.Map);
        var draft = new TileCollisionDraft(replayed, [(dirty, plane)]);
        draft.Rebake(document, catalogs);
        draft.Reserve();
        draft.Install();
        AssertRows(Capture(live), Capture(replayed));
        replayed = Twin(map);
        Apply(replayed, copy.Operations);
        Assert.Equal(live.Regions, replayed.Regions);
    }

    private static void Apply(TileCollisionMap map, Operation[] operations)
    {
        foreach (var (action, region) in operations)
        {
            Assert.Equal(action == KHAOZ_TILES_REMOVE, map.HasRegion(region));
            if (action == KHAOZ_TILES_REMOVE) map.RemoveRegion(region);
            else map.EnsureRegion(region);
        }
    }

    internal static TileCollisionMap Twin(TileCollisionMap map)
    {
        var twin = new TileCollisionMap(map.PlaneCount);
        foreach (var region in map.Regions)
        {
            twin.EnsureRegion(region);
            using var from = new TileCollisionFlagsView(map.Block(region));
            using var to = new TileCollisionFlagsView(twin.Block(region));
            from.Values.CopyTo(to.Values);
        }
        return twin;
    }

    internal static TileCollisionMap Live(RebakeOracle.Prior stored)
    {
        var map = new TileCollisionMap(stored.PlaneCount);
        foreach (var (key, planes) in stored.Regions)
        {
            RegionCoord region = new(key.Rx, key.Rz);
            map.EnsureRegion(region);
            using var to = new TileCollisionFlagsView(map.Block(region));
            for (int plane = 0; plane < planes.Length; plane++)
                Array.ConvertAll(planes[plane], bits => (ushort)bits).AsSpan().CopyTo(to.Plane(plane));
        }
        return map;
    }
}
