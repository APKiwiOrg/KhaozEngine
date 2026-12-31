using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Native.Interop.khaoz_tiles_action;
using static KhaozEngine.Native.Interop.khaoz_tiles_admission_reason;
using static KhaozEngine.Tests.WorldData.TileBakeParityTests;
using static KhaozEngine.Tests.WorldData.TileMapParityTests;
using static KhaozEngine.Tests.WorldData.TileMapReads;
using static KhaozEngine.Tests.WorldData.TileProductFixture;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Bakes and rebakes live collision maps and compares them with the frozen rules.</summary>
[Collection("AllocSensitive")]
public sealed class TileBakeBridgeTests
{
    private const int TileCount = TileRegion.TileCount;
    private const TileCollisionFlags Custom = (TileCollisionFlags)0x4000, Later = (TileCollisionFlags)0x2000;

    private static readonly RegionCoord Home = default, West = new(-1, 0), South = new(0, -1), East = new(5, 5);

    /// <summary>One tile whose rebake reaches West, South and Home.</summary>
    private static readonly TileRect Seam = new(0, 0, 1, 1);

    private static void Soil(TileWorldDocument document, RegionCoord region) =>
        document.GetOrCreateRegion(region).Planes[0].UnderlayOrAlloc().Fill((ushort)9);

    private static TileWorldDocument Soiled(params RegionCoord[] regions)
    {
        var document = new TileWorldDocument { PlaneCount = 2 };
        foreach (var region in regions) Soil(document, region);
        return document;
    }

    private static khaoz_tiles_admission_reason Denied(Action attempt) => Assert.Throws<TileAdmissionException>(attempt).Reason;

    [NativeFact]
    public void GroundRuleMasksFollowWorldOrderAndAdoptedFlagsSurviveRemoval()
    {
        var document = Soiled(East, Home, West);
        var catalogs = Catalogs();
        document.AddObject("oak", -1, 9, 1, rotation: 0);

        var expected = TileFrozenCollision.Bake(document, catalogs, gameRule: true);
        AssertRows(expected, Stored(TileCollisionBaker.Bake(document, catalogs, BakeOracle.GameBlocks)));
        TileCollisionMap map;
        using (TileVersionReads.Open(document))
            map = TileBakeAdapter.Bake(document, catalogs, BakeOracle.GameBlocks);
        AssertRows(expected, Stored(map));

        using var held = new TileCollisionFlagsView(map.Block(West));
        map.RemoveRegion(West);
        Assert.False(map.HasRegion(West));
        int stride = map.PlaneCount * TileCount;
        Assert.True(held.Values.SequenceEqual(expected.Flags.AsSpan(2 * stride, stride)));
    }

    [NativeFact]
    public void StagedRebakeRestoresFlagsAndRegionOrder()
    {
        var document = Soiled(Home, West, East);
        var catalogs = Catalogs();
        using var lifetime = TileVersionReads.Open(document);
        var map = TileCollisionBaker.Bake(document, catalogs);
        var before = Stored(map);

        document.RemoveRegion(West);
        Soil(document, South);
        document.SetSettings(0, 0, 0, TileSettings.Blocked);
        var expected = TileFrozenCollision.Rebake(before, document, catalogs, (Seam, 0));
        using var current = Read(document, catalogs);
        using var edit = TileBakeAdapter.Stage(current, map, [(Seam, 0)]);
        Assert.NotNull(edit);
        AssertRows(before, Stored(map));
        edit.Exchange();
        AssertRows(expected, Stored(map));
        Assert.False(map.HasRegion(West));
        Assert.True(map.HasRegion(South));
        edit.Exchange();
        AssertRows(before, Stored(map));
        Assert.Throws<InvalidOperationException>(edit.Exchange);
    }

    [NativeFact]
    public void RefusedRebakeAndFailedAdoptionLeaveStagedChangesUnpublished()
    {
        var document = Soiled(Home, West);
        var catalogs = Catalogs();
        using var lifetime = TileVersionReads.Open(document);
        using var initial = Read(document, catalogs);
        var map = TileBakeAdapter.Bake(initial, 2);
        var before = Stored(map);
        Soil(document, South);
        document.SetSettings(0, 0, 0, TileSettings.Blocked);
        using var current = Read(document, catalogs);

        var refuses = new TileRect(int.MinValue, 0, 1, 1);
        var error = Refused<ArgumentOutOfRangeException>(current,
            world => TileBakeAdapter.Stage(world, map, [(Seam, 0), (refuses, 0)])?.Dispose());
        Assert.Equal("n", error.ParamName);
        AssertRows(before, Stored(map));

        TileNativeBlock.FailNextCreationForTests();
        Refused<OutOfMemoryException>(current, world => TileBakeAdapter.Stage(world, map, [(Seam, 0)])?.Dispose());
        AssertRows(before, Stored(map));
        using var kept = TileBakeAdapter.Stage(current, map, [(Seam, 0)]);
        Assert.NotNull(kept);
        kept.Exchange();
        Assert.Equal(TileCollisionFlags.Blocked, map.Get(0, 0, 0));
        Assert.True(map.HasRegion(South));
    }

    /// <summary>What a joined rebake has to answer like one rebake after the other, or has to leave to them.</summary>
    [NativeTheory]
    [InlineData("overlap")]
    [InlineData("seam")]
    [InlineData("large object")]
    [InlineData("nothing")]
    [InlineData("far over nothing")]
    [InlineData("region comes and goes")]
    [InlineData("stray object")]
    [InlineData("empty footprint")]
    [InlineData("flags of a game")]
    [InlineData("more than a hundred areas")]
    [InlineData("object before its region")]
    [InlineData("object after its region")]
    public void ManyAreasRebakeTogetherAsOneAfterTheOther(string change)
    {
        var document = Soiled(Home, West, East);
        var catalogs = Catalogs();
        document.AddObject("oak", 20, 30, 0, rotation: 0);
        using var lifetime = TileVersionReads.Open(document);
        var managed = TileCollisionBaker.Bake(document, catalogs);
        TileCollisionMap map;
        using (var initial = Read(document, catalogs)) map = TileBakeAdapter.Bake(initial, 2);
        var before = Stored(map);

        List<(TileRect Rect, int Plane)> areas = [(new(18, 28, 6, 6), 0), (new(20, 30, 9, 2), 0), (new(3, 3, 0, 5), 0), (new(-2, 5, 4, 4), 1)];
        // One changed tile for each of the two areas that share rows, and neither area covers both.
        document.SetSettings(18, 30, 0, TileSettings.Blocked);
        document.SetSettings(28, 31, 0, TileSettings.Blocked);
        switch (change)
        {
            case "seam":
                document.AddObject("oak", -1, 6, 1, rotation: 0);
                break;
            case "large object":
                catalogs.Archetypes["oak"].SizeX = 150;
                document.AddObject("oak", -60, 7, 1, rotation: 0);
                break;
            case "nothing":
                // The object stands on the last tiles beside an empty region, whose tiles are the dirty ones.
                document.AddObject("oak", 62, 40, 0, rotation: 0);
                areas.Add((new(65, 38, 8, 8), 0));
                break;
            case "far over nothing":
                areas.Add((new(-400, -400, 800, 800), 0));
                areas.Add((new(-400, -400, 800, 800), 1));
                break;
            case "region comes and goes":
                document.RemoveRegion(West);
                Soil(document, South);
                areas.Add((new(5, -3, 2, 6), 0));
                break;
            case "stray object":
                document.GetRegion(West)!.Objects.Add(new TileObject { Id = 900, ArchetypeId = "oak", X = 21, Z = 29, Plane = 0 });
                break;
            case "empty footprint":
                catalogs.Archetypes["oak"].SizeZ = 0;
                break;
            case "flags of a game":
                foreach (var tile in (TileCoord[])[new(20, 30, 0), new(20, 30, 1), new(40, 40, 0), new(-1, 6, 1)])
                {
                    map.Or(tile.X, tile.Z, tile.Plane, Custom);
                    managed.Or(tile.X, tile.Z, tile.Plane, Custom);
                }
                before = Stored(map);
                break;
            case "more than a hundred areas":
                document.AddObject("oak", -1, 40, 0, rotation: 0);
                for (int i = 0; i < 130; i++) areas.Add((new(i % 48, 38 + i / 48, 1, 1), 0));
                break;
            case "object before its region" or "object after its region":
                // The object reaches a region that is new. The first area sees the object, the second one the region.
                catalogs.Archetypes["oak"].SizeX = 3;
                Soil(document, new(1, 0));
                document.AddObject("oak", 62, 10, 0, rotation: 0);
                areas = [(new(61, 10, 1, 1), 0), (new(75, 10, 1, 1), 0)];
                if (change == "object after its region") areas.Reverse();
                break;
        }
        (TileRect, int)[] asked = [.. areas];
        var expected = TileFrozenCollision.Rebake(before, document, catalogs, asked);
        foreach (var (rect, plane) in areas) TileCollisionBaker.Rebake(managed, document, catalogs, rect, plane);
        AssertRows(expected, Stored(managed));

        using var current = Read(document, catalogs);
        using var edit = TileBakeAdapter.Stage(current, map, asked);
        Assert.NotNull(edit);
        AssertRows(before, Stored(map));
        edit.Exchange();
        AssertRows(expected, Stored(map));
        edit.Exchange();
        AssertRows(before, Stored(map));
    }

    /// <summary>The areas before the refused one stand in the frozen map, and none of them reaches the map here.</summary>
    [NativeTheory]
    [InlineData("coordinate")]
    [InlineData("reach")]
    [InlineData("plane below")]
    [InlineData("plane above")]
    [InlineData("object past the end")]
    [InlineData("region past the end")]
    public void ARefusedAreaRefusesEveryAreaWithTheFrozenReason(string refusal)
    {
        const int last = int.MaxValue / TileRegion.Size;
        var document = Soiled(Home, West);
        var catalogs = Catalogs();
        using var lifetime = TileVersionReads.Open(document);
        var managed = TileCollisionBaker.Bake(document, catalogs);
        TileCollisionMap map;
        using (var initial = Read(document, catalogs)) map = TileBakeAdapter.Bake(initial, 2);
        var before = Stored(map);
        document.SetSettings(5, 5, 0, TileSettings.Blocked);
        (TileRect Rect, int Plane) refused = (new(8, 8, 1, 1), 0);
        switch (refusal)
        {
            case "coordinate": refused = (new(int.MinValue, 0, 1, 1), 0); break;
            case "reach": refused = (new(int.MinValue + 2, 0, 1, 1), 0); break;
            case "plane below": refused.Plane = -1; break;
            case "plane above": refused.Plane = 2; break;
            case "object past the end":
                document.GetRegion(Home)!.Objects.Add(new TileObject { Id = 900, ArchetypeId = "oak", X = int.MaxValue, Z = 9, Plane = 0 });
                break;
            case "region past the end":
                Soil(document, new(last, 0));
                refused.Rect = new(last * TileRegion.Size + 5, 5, 1, 1);
                break;
        }
        // The first area is far enough from the object that only the second one asks for it.
        (TileRect, int)[] areas = refusal == "object past the end" ? [(new(5, 5, 1, 1), 1), refused] : [(new(5, 5, 1, 1), 0), refused, (new(9, 9, 1, 1), 0)];

        var expected = Record.Exception(() => TileFrozenCollision.Rebake(before, document, catalogs, areas));
        Assert.NotNull(expected);
        AssertSame(Record.Exception(() =>
        {
            foreach (var (rect, plane) in areas) TileCollisionBaker.Rebake(managed, document, catalogs, rect, plane);
        }));
        using var current = Read(document, catalogs);
        AssertSame(Refused<Exception>(current, world => TileBakeAdapter.Stage(world, map, areas)?.Dispose()));
        AssertRows(before, Stored(map));

        void AssertSame(Exception? actual)
        {
            Assert.Equal(expected.GetType(), actual?.GetType());
            Assert.Equal((expected as ArgumentException)?.ParamName, (actual as ArgumentException)?.ParamName);
        }
    }

    [NativeFact]
    public void PublishedRebakesOnlyRestoreInReverseOrder()
    {
        var document = Soiled(Home);
        var catalogs = Catalogs();
        using var lifetime = TileVersionReads.Open(document);
        using var initial = Read(document, catalogs);
        var map = TileBakeAdapter.Bake(initial, 2);
        var before = Stored(map);

        document.SetSettings(0, 0, 0, TileSettings.Blocked);
        using var first = Read(document, catalogs);
        using var outer = TileBakeAdapter.Stage(first, map, [(Seam, 0)]);
        Assert.NotNull(outer);
        outer.Exchange();
        var afterOuter = Stored(map);

        document.SetSettings(1, 1, 0, TileSettings.Blocked);
        using var second = Read(document, catalogs);
        using var inner = TileBakeAdapter.Stage(second, map, [(new(1, 1, 1, 1), 0)]);
        Assert.NotNull(inner);
        inner.Exchange();
        var afterInner = Stored(map);
        Assert.Equal(KHAOZ_TILES_STALE_BASE, Denied(outer.Exchange));
        AssertRows(afterInner, Stored(map));
        inner.Exchange();
        AssertRows(afterOuter, Stored(map));
        outer.Exchange();
        AssertRows(before, Stored(map));
    }

    [NativeFact]
    public void RebakePreservesPreviouslyReturnedRegions()
    {
        RegionCoord far = new(9, 9);
        var document = Soiled(far, East);
        var catalogs = Catalogs();
        using var worldLifetime = TileVersionReads.Open(document);
        using var initial = Read(document, catalogs);
        var starting = TileFrozenCollision.Bake(document, catalogs);
        var map = TileCollisionBaker.Bake(document, catalogs);
        var regions = map.Regions;

        // The map now has a free slot, which no copy of its rows shows.
        map.RemoveRegion(far);
        map.Or(East.OriginX + 7, East.OriginZ + 8, 1, Custom);
        Soil(document, Home);
        Soil(document, West);
        Rebake([West, East, Home]);
        document.RemoveRegion(West);
        Rebake([East, Home]);
        Soil(document, West);
        Soil(document, South);
        document.AddObject("oak", 0, 0, 0, rotation: 1);
        Rebake([South, East, Home, West]);
        map.Or(1, 1, 0, Custom);
        document.SetSettings(1, 0, 0, TileSettings.Blocked);
        Rebake([South, East, Home, West]);
        Assert.Equal((Custom, TileCollisionFlags.None), (map.Get(East.OriginX + 7, East.OriginZ + 8, 1) & Custom, map.Get(1, 1, 0)));

        // The edit that came after the preparation has to stay.
        map.Or(1, 1, 0, Custom);
        using var current = Read(document, catalogs);
        using var prepared = TileBakeAdapter.Stage(current, map, [(Seam, 0)]);
        Assert.NotNull(prepared);
        map.Or(East.OriginX, East.OriginZ, 0, Later);
        var kept = Stored(map);
        for (int attempt = 0; attempt < 2; attempt++)
        {
            Assert.Equal(KHAOZ_TILES_STALE_BASE, Denied(prepared.Exchange));
            AssertRows(kept, Stored(map));
        }
        Assert.Same(regions, map.Regions);
        AssertRows(TileFrozenCollision.Bake(document, catalogs), Stored(TileBakeAdapter.Bake(current, 2)));
        AssertRows(starting, Stored(TileBakeAdapter.Bake(initial, 2)));

        void Rebake(RegionCoord[] order)
        {
            var expected = TileFrozenCollision.Rebake(Stored(map), document, catalogs, (Seam, 0));
            TileCollisionBaker.Rebake(map, document, catalogs, Seam, 0);
            Assert.Same(regions, map.Regions);
            Assert.Equal(order, regions);
            var actual = Stored(map);
            Assert.Equal(order.Length, expected.Keys.Length);
            foreach (var region in order) Assert.Equal(Flags(expected, region), Flags(actual, region));
        }

        static ushort[] Flags(MapRows rows, RegionCoord region)
        {
            int stride = rows.PlaneCount * TileCount;
            return rows.Flags[(Array.IndexOf(rows.Keys, region) * stride)..][..stride];
        }
    }

    [NativeFact]
    public void BothBakesInstallEveryStepAsTheOracle()
    {
        foreach (var command in (TileCommand[])[.. BakeOracle.Cases(), .. RebakeOracle.Cases()])
        {
            bool full = command.Word(0) == BakeOracle.BakeOperation;
            int at = 1, end = command.Payload.Length / sizeof(uint);
            var scenes = BakeOracle.Scenes(command, ref at);
            var stored = full ? [] : RebakeOracle.ReadPriors(command, ref at);
            var document = new TileWorldDocument();
            var catalogs = new TileWorldCatalogs();
            using var worldLifetime = TileVersionReads.Open(document);
            List<TileRow[]> answers = [];
            foreach (var scene in scenes)
            {
                catalogs = Apply(document, catalogs, scene);
                using var read = Read(document, catalogs);
                if (full) answers.Add([.. Baked(read, scene.World.Heights.PlaneCount)]);
                for (int query = full ? end : at; query < end;) answers.Add([.. Rebaked(read, stored, RebakeOracle.ReadQuery(command, ref query))]);
            }
            TileOracleTests.AssertRows(command, TileUnbuildableSteps.Rows(command, answers));
        }

        static IReadOnlyList<TileRow> Baked(in TileVersionHold read, int planes)
        {
            TileCollisionMap map;
            try
            {
                map = TileBakeAdapter.Bake(read, planes);
            }
            catch (Exception error)
            {
                return TileOutcomeRows.Failure(error);
            }
            return Rows(new(Stored(map), [.. map.Regions.Select(region => new Operation(KHAOZ_TILES_UPSERT, region))]));
        }

        static IReadOnlyList<TileRow> Rebaked(in TileVersionHold read, RebakeOracle.Prior[] stored, RebakeOracle.Query query)
        {
            var map = TileRebakeParityTests.Live(stored[query.Map]);
            var before = Stored(map);
            TileBakeAdapter.Edit? staged;
            try
            {
                staged = TileBakeAdapter.Stage(read, map, [(new(query.X, query.Z, query.Width, query.Height), query.Plane)]);
            }
            catch (Exception error)
            {
                AssertRows(before, Stored(map));
                return TileOutcomeRows.Failure(error);
            }
            using var edit = staged;
            AssertRows(before, Stored(map));
            if (edit is null) return Rows(new(before, []));
            edit.Exchange();
            var after = Stored(map);
            edit.Exchange();
            AssertRows(before, Stored(map));
            return Rows(new(after, [.. edit.RegionsForTests
                .Select(change => new Operation(change.Added ? KHAOZ_TILES_UPSERT : KHAOZ_TILES_REMOVE, change.Region))]));
        }
    }

    [NativeFact]
    public void RebakesThatNeverRanStayApartAndChangeNothing()
    {
        var document = Complete();
        var catalogs = Catalogs();
        using var worldLifetime = TileVersionReads.Open(document);
        var map = new TileCollisionMap(3);
        foreach (var region in (RegionCoord[])[South, Home]) map.EnsureRegion(region);
        var regions = map.Regions;
        var rows = Stored(map);

        // Three planes over a world with two are refused, unless there is nothing to do.
        var full = Read(document, catalogs);
        Refused<NotSupportedException>(full, world => TileBakeAdapter.Stage(world, map, [(Seam, 0)])?.Dispose());
        var mismatch = Assert.Throws<TileWorldException>(() => TileCollisionBaker.Rebake(map, document, catalogs, Seam, 0));
        Assert.Equal((TileWorldRefusal.CollisionPlaneCountMismatch, 3, 2), (mismatch.Reason, mismatch.ActualPlaneCount, mismatch.ExpectedPlaneCount));
        foreach (var nothing in (TileRect[])[Seam with { Width = 0 }, Seam with { Height = -3 }])
        {
            Assert.Null(TileBakeAdapter.Stage(full, map, [(nothing, -7)]));
            TileCollisionBaker.Rebake(map, document, catalogs, nothing, plane: -7);
        }
        full.Dispose();
        foreach (var dirty in (TileRect[])[Seam, Seam with { Width = 0 }])
            Refused<ObjectDisposedException>(full, world => TileBakeAdapter.Stage(world, map, [(dirty, 0)])?.Dispose());
        var uncatalogued = Complete();
        using var bareWorld = TileVersionReads.Open(uncatalogued);
        using var bare = Read(uncatalogued, catalogs: null);
        var refusal = Refused<TileAdmissionException>(bare, world => TileBakeAdapter.Stage(world, map, [(Seam, 0)])?.Dispose());
        Assert.Equal(KHAOZ_TILES_CATALOG_UNAVAILABLE, refusal.Reason);

        Assert.Same(regions, map.Regions);
        AssertRows(rows, Stored(map));
    }

    [NativeFact]
    public void EveryExitReleasesItsBlocksAndItsEdit()
    {
        var baseline = TileLayerTests.Settle();
        Leave();
        Assert.Equal(baseline, TileLayerTests.Settle());

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void Leave()
        {
            var document = Soiled(Home, West);
            var catalogs = Catalogs();
            using var worldLifetime = TileVersionReads.Open(document);
            using var initial = Read(document, catalogs);
            var map = TileBakeAdapter.Bake(initial, 2);
            Assert.Equal("planes", Refused<ArgumentException>(initial, world => TileBakeAdapter.Bake(world, 3)).ParamName);

            document.RemoveRegion(West);
            Soil(document, South);
            using var read = Read(document, catalogs);
            Refused<ArgumentOutOfRangeException>(read, world => TileBakeAdapter.Stage(world, map, [(Seam, 0), (Seam, 2)])?.Dispose());
            TileNativeBlock.FailNextCreationForTests();
            Refused<OutOfMemoryException>(read, world => TileBakeAdapter.Stage(world, map, [(Seam, 0)])?.Dispose());
            foreach (int exchanges in (int[])[0, 2, 1])
            {
                using var edit = TileBakeAdapter.Stage(read, map, [(Seam, 0)]);
                for (int i = 0; i < exchanges; i++) edit!.Exchange();
            }
            Assert.True(map.HasRegion(South));
        }
    }

    /// <summary>A write that changes no flag and no region is none, so a rebake prepared before it can still be published.</summary>
    [NativeFact]
    public void EditsThatChangeNothingKeepAPreparedRebakeAndAllocateNothing()
    {
        const int x = 5, z = 6;
        var document = Soiled(Home, East);
        var catalogs = Catalogs();
        using var worldLifetime = TileVersionReads.Open(document);
        var map = TileCollisionBaker.Bake(document, catalogs);
        map.Or(x, z, 1, TileCollisionFlags.WallN);
        var before = Stored(map);
        document.SetSettings(0, 0, 0, TileSettings.Blocked);
        using var read = Read(document, catalogs);
        using var prepared = TileBakeAdapter.Stage(read, map, [(Seam, 0)]);

        map.EnsureRegion(Home);
        map.RemoveRegion(South);
        map.Or(x, z, 1, TileCollisionFlags.WallN);
        map.Or(x, z, 1, TileCollisionFlags.None);
        map.Or(-1, 0, 0, TileCollisionFlags.Blocked);
        map.Clear(new(-3, 0, 5, 3), 0);
        map.Clear(new(x, z, 0, 1), 1);
        foreach (int plane in (int[])[-1, 2])
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => map.Or(0, 0, plane, TileCollisionFlags.Blocked));
            Assert.Throws<ArgumentOutOfRangeException>(() => map.Clear(Home.Rect, plane));
        }
        Assert.Throws<InvalidOperationException>(() => map.Clear(new(int.MaxValue, 0, 2, 1), 0));
        AssertRows(before, Stored(map));
        prepared!.Exchange();
        Assert.Equal(TileCollisionFlags.Blocked, map.Get(0, 0, 0));

        AllocationMeasurement.NoPerCallAllocation("edits of a collision map", () =>
        {
            map.Or(x, z, 1, TileCollisionFlags.Blocked);
            map.Clear(new(x, z, 1, 1), 1);
            map.Or(x, z, 1, TileCollisionFlags.WallN);
            map.EnsureRegion(Home);
            map.RemoveRegion(South);
        });
    }

    [NativeFact]
    public void PublishingAndRestoringAnEditAllocateNothing()
    {
        var document = Soiled(Home, West);
        var catalogs = Catalogs();
        using var worldLifetime = TileVersionReads.Open(document);
        TileCollisionMap map;
        using (var initial = Read(document, catalogs)) map = TileBakeAdapter.Bake(initial, 2);
        document.RemoveRegion(West);
        Soil(document, South);
        document.SetSettings(1, 1, 0, TileSettings.Blocked);
        using var read = Read(document, catalogs);
        using var warm = TileBakeAdapter.Stage(read, map, [(Seam, 0)]);
        warm!.Exchange();
        warm.Exchange();
        using var edit = TileBakeAdapter.Stage(read, map, [(Seam, 0)]);
        Assert.Equal(0, AllocationMeasurement.Measure("publish and restore", () =>
        {
            edit!.Exchange();
            edit.Exchange();
        }));
    }
}
