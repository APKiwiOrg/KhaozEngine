using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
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
using static KhaozEngine.Tests.WorldData.TileProductFixture;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Installs native bakes into live managed maps and compares them with the oracle and with maps that the shipping baker edits.</summary>
[Collection("AllocSensitive")]
public sealed class TileBakeBridgeTests
{
    private const int TileCount = TileRegion.TileCount;
    private const TileCollisionFlags Custom = (TileCollisionFlags)0x4000, Later = (TileCollisionFlags)0x2000;

    private static readonly RegionCoord Home = default, West = new(-1, 0), South = new(0, -1), East = new(5, 5);

    /// <summary>One tile whose rebake reaches West, South and Home.</summary>
    private static readonly TileRect Seam = new(0, 0, 1, 1);

    /// <summary>The stored flags themselves, also of a key whose tiles no world coordinate reaches.</summary>
    private static MapRows Stored(TileCollisionMap map)
    {
        RegionCoord[] regions = [.. map.Regions];
        int stride = map.PlaneCount * TileCount;
        var flags = new ushort[regions.Length * stride];
        for (int i = 0; i < regions.Length; i++)
        {
            using var held = new TileCollisionFlagsView(map.Block(regions[i]));
            held.Values.CopyTo(flags.AsSpan(i * stride, stride));
        }
        return new(map.PlaneCount, regions, flags);
    }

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
        var managed = TileCollisionBaker.Bake(document, catalogs);
        var before = Stored(managed);
        using var initial = Read(document, catalogs);
        var map = TileBakeAdapter.Bake(initial, 2);

        document.RemoveRegion(West);
        Soil(document, South);
        document.SetSettings(0, 0, 0, TileSettings.Blocked);
        TileCollisionBaker.Rebake(managed, document, catalogs, Seam, 0);
        using var current = Read(document, catalogs);
        using var edit = TileBakeAdapter.Stage(current, map, [(Seam, 0)]);
        Assert.NotNull(edit);
        AssertRows(before, Stored(map));
        edit.Exchange();
        AssertRows(Stored(managed), Stored(map));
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
    [InlineData("more than the managed limit")]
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
            case "more than the managed limit":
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
        var union = TileRebakeParityTests.Twin(managed);
        var draft = new TileCollisionDraft(union, asked);
        draft.Rebake(document, catalogs);
        draft.Reserve();
        draft.Install();
        AssertRows(expected, Stored(union));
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
        var world = TileNativeWorld.Of(document);
        using var initial = world.Publish(catalogs).Hold();
        TileCollisionMap map, live = TileCollisionBaker.Bake(document, catalogs);
        map = TileBakeAdapter.Bake(initial, 2);
        var startingRows = Stored(live);
        using var mapMirror = map.StartNativeMirror();
        var regions = map.Regions;

        // Both maps now have a free slot that no published copy shows.
        Edit(edited => edited.RemoveRegion(far));
        Edit(edited => edited.Or(East.OriginX + 7, East.OriginZ + 8, 1, Custom));
        Soil(document, Home);
        Soil(document, West);
        Rebake([West, East, Home]);
        document.RemoveRegion(West);
        Rebake([East, Home]);
        Soil(document, West);
        Soil(document, South);
        document.AddObject("oak", 0, 0, 0, rotation: 1);
        Rebake([South, East, Home, West]);
        Edit(edited => edited.Or(1, 1, 0, Custom));
        document.SetSettings(1, 0, 0, TileSettings.Blocked);
        Rebake([South, East, Home, West]);
        Assert.Equal((Custom, TileCollisionFlags.None), (map.Get(East.OriginX + 7, East.OriginZ + 8, 1) & Custom, map.Get(1, 1, 0)));

        // The edit that came after the preparation has to stay, and the next read has to get it.
        map.Or(1, 1, 0, Custom);
        using var current = world.Publish(catalogs).Hold();
        var batch = TileBakeAdapter.Prepare(current, map, Seam, 0)!;
        Assert.NotEmpty(batch.Changes);
        using var prepared = TileMapMirror.Read(map);
        map.Or(East.OriginX, East.OriginZ, 0, Later);
        var kept = Stored(map);
        Assert.Equal(KHAOZ_TILES_STALE_BASE, Denied(() => map.Install(batch)));
        AssertRows(kept, Stored(map));
        using var next = TileMapMirror.Read(map);
        Assert.Equal(prepared.Generation + 1, next.Generation);
        AssertRows(kept, Stored(next.Copy()));
        Assert.Equal(KHAOZ_TILES_STALE_BASE, Denied(() => map.Install(batch)));
        using var again = TileMapMirror.Read(map);
        Assert.True(again.SharesPublicationForTests(next));
        Assert.Same(regions, map.Regions);
        AssertRows(kept, Stored(map));

        AssertRows(Stored(TileCollisionBaker.Bake(document, catalogs)), Stored(TileBakeAdapter.Bake(current, 2)));
        AssertRows(startingRows, Stored(TileBakeAdapter.Bake(initial, 2)));

        void Edit(Action<TileCollisionMap> edit)
        {
            edit(map);
            edit(live);
        }

        void Rebake(RegionCoord[] order)
        {
            using var read = Read(document, catalogs);
            TileBakeAdapter.Rebake(read, map, Seam, 0);
            TileCollisionBaker.Rebake(live, document, catalogs, Seam, 0);
            Assert.Equal(order, live.Regions);
            Assert.Equal(order, regions);
            Assert.Same(regions, map.Regions);
            AssertRows(Stored(live), Stored(map));
            using var installed = TileMapMirror.Read(map);
            AssertRows(Stored(live), Stored(installed.Copy()));

            // The same rebake again finds nothing to change, so it leaves no mark.
            TileBakeAdapter.Rebake(read, map, Seam, 0);
            using var repeated = TileMapMirror.Read(map);
            Assert.True(repeated.SharesPublicationForTests(installed));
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
            using var mirror = map.StartNativeMirror();
            var before = Stored(map);
            TileRect dirty = new(query.X, query.Z, query.Width, query.Height);
            var staged = TileRebakeParityTests.Live(stored[query.Map]);
            IReadOnlyList<TileRow>? refused = null;
            TileBakeAdapter.Edit? edit = null;
            try
            {
                edit = TileBakeAdapter.Stage(read, staged, [(dirty, query.Plane)]);
            }
            catch (Exception error)
            {
                refused = TileOutcomeRows.Failure(error);
            }
            AssertRows(before, Stored(staged));
            using var held = edit;
            TileCollisionBatch? batch;
            try
            {
                batch = TileBakeAdapter.Prepare(read, map, dirty, query.Plane);
            }
            catch (Exception error)
            {
                AssertRows(before, Stored(map));
                var failure = TileOutcomeRows.Failure(error);
                Assert.Equal(failure, refused);
                return failure;
            }
            Assert.Null(refused);
            if (batch is null) return Rows(new(before, []));
            map.Install(batch);
            held?.Exchange();
            AssertRows(Stored(map), Stored(staged));
            held?.Exchange();
            AssertRows(before, Stored(staged));
            using var next = TileMapMirror.Read(map);
            AssertRows(Stored(map), Stored(next.Copy()));
            return Rows(new(Stored(map), [.. batch.Changes.Where(change => change.Flags is null || !before.Stores(change.Region))
                .Select(change => new Operation(change.Flags is null ? KHAOZ_TILES_REMOVE : KHAOZ_TILES_UPSERT, change.Region))]));
        }
    }

    [NativeFact]
    public void FailedRebakesKeepTheMapItsViewAndItsMarks()
    {
        Fails(16307, new(63, 5, 1, 1), 2);
        Fails(16307, new(63, 5, 1, 1), -1);
        Fails(16308, new(int.MinValue + 1, 0, 1, 1), 0);

        static void Fails(uint step, TileRect dirty, int plane)
        {
            const int edited = 9;
            var command = RebakeOracle.Cases().Single(row => row.Step == step);
            int at = 1;
            var scene = Assert.Single(BakeOracle.Scenes(command, ref at));
            var stored = Assert.Single(RebakeOracle.ReadPriors(command, ref at));
            var document = new TileWorldDocument();
            var catalogs = Apply(document, new(), scene);
            using var worldLifetime = TileVersionReads.Open(document);
            using var read = Read(document, catalogs);
            var map = TileRebakeParityTests.Live(stored);
            using var mapMirror = map.StartNativeMirror();
            var regions = map.Regions;
            var original = Stored(map);
            using var held = TileMapMirror.Read(map);

            // An edit that no publication holds yet, in the region that the oracle keeps.
            var (key, planes) = stored.Regions[1];
            planes[1][edited] |= (int)Custom;
            map.Or(key.Rx * TileRegion.Size + edited, key.Rz * TileRegion.Size, 1, Custom);
            var live = TileRebakeParityTests.Live(stored);
            var rows = Stored(live);
            AssertRows(rows, Stored(map));

            var expected = RebakeOracle.Rebaked(scene, stored, new(0, dirty.X, dirty.Z, dirty.Width, dirty.Height, plane), out var reached);
            var open = Assert.Throws<ArgumentOutOfRangeException>(() => TileCollisionBaker.Rebake(live, document, catalogs, dirty, plane));
            AssertRows(rows, Stored(live));
            var managed = Assert.Throws<ArgumentOutOfRangeException>(() => TileCollisionBaker.RebakeManaged(live, document, catalogs, dirty, plane));
            Assert.Equal(expected, TileOutcomeRows.Failure(open));
            var native = Refused<ArgumentOutOfRangeException>(read, world => TileBakeAdapter.Rebake(world, map, dirty, plane));
            Assert.Equal(expected, TileOutcomeRows.Failure(managed));
            Assert.Equal(expected, TileOutcomeRows.Failure(native));
            RegionCoord removed = Assert.Single(original.Keys.Except(live.Regions));
            Assert.Equal(reached, Rows(new(Stored(live), [new(KHAOZ_TILES_REMOVE, removed)])));

            Assert.Same(regions, map.Regions);
            Assert.Equal(rows.Keys, regions);
            AssertRows(rows, Stored(map));
            // The earlier write is still waiting for the next comparison publication.
            Task refreshed = mapMirror.Gates.ObserveNextWriter();
            using var next = TileMapMirror.Read(map);
            Assert.True(refreshed.IsCompleted);
            Assert.Equal(held.Generation + 1, next.Generation);
            AssertRows(rows, Stored(next.Copy()));
            AssertRows(original, Stored(held.Copy()));
        }
    }

    [NativeFact]
    public void RebakesThatNeverRanStayApartAndChangeNothing()
    {
        var document = Complete();
        var catalogs = Catalogs();
        using var worldLifetime = TileVersionReads.Open(document);
        TileCollisionMap map = Deeper(), live = Deeper();
        using var mapMirror = map.StartNativeMirror();
        using var held = TileMapMirror.Read(map);
        var regions = map.Regions;
        var rows = Stored(map);

        // Three planes over a world with two are refused, unless there is nothing to do.
        var full = Read(document, catalogs);
        Refused<NotSupportedException>(full, world => TileBakeAdapter.Rebake(world, map, Seam, 0));
        var mismatch = Assert.Throws<TileWorldException>(() => TileCollisionBaker.Rebake(live, document, catalogs, Seam, 0));
        Assert.Equal((TileWorldRefusal.CollisionPlaneCountMismatch, 3, 2), (mismatch.Reason, mismatch.ActualPlaneCount, mismatch.ExpectedPlaneCount));
        TileCollisionBaker.Rebake(live, document, catalogs, Seam with { Width = 0 }, 0);
        AssertRows(rows, Stored(live));
        foreach (var nothing in (TileRect[])[Seam with { Width = 0 }, Seam with { Height = -3 }])
            TileBakeAdapter.Rebake(full, map, nothing, plane: -7);
        full.Dispose();
        foreach (var dirty in (TileRect[])[Seam, Seam with { Width = 0 }])
            Refused<ObjectDisposedException>(full, world => TileBakeAdapter.Rebake(world, map, dirty, 0));
        var uncatalogued = Complete();
        using var bareWorld = TileVersionReads.Open(uncatalogued);
        using var bare = Read(uncatalogued, catalogs: null);
        var refusal = Refused<TileAdmissionException>(bare, world => TileBakeAdapter.Rebake(world, map, Seam, 0));
        Assert.Equal(KHAOZ_TILES_CATALOG_UNAVAILABLE, refusal.Reason);

        Assert.Same(regions, map.Regions);
        AssertRows(rows, Stored(map));
        using var next = TileMapMirror.Read(map);
        Assert.True(next.SharesPublicationForTests(held));

        // An empty rectangle leaves an edit that no publication holds yet to the next read.
        map.Or(9, 9, 1, Custom);
        Task refreshed = mapMirror.Gates.ObserveNextWriter();
        using var again = Read(document, catalogs);
        TileBakeAdapter.Rebake(again, map, Seam with { Width = 0 }, plane: -7);
        Assert.False(refreshed.IsCompleted);
        using var edited = TileMapMirror.Read(map);
        Assert.True(refreshed.IsCompleted);

        static TileCollisionMap Deeper()
        {
            var deeper = new TileCollisionMap(3);
            foreach (var region in (RegionCoord[])[South, Home]) deeper.EnsureRegion(region);
            return deeper;
        }
    }

    /// <summary>Nothing else bakes while this collection runs, so each token from the first to the last is one of these.</summary>
    [NativeFact]
    public unsafe void EveryExitReleasesItsResultAndItsMapLease()
    {
        var document = Soiled(Home, West);
        var catalogs = Catalogs();
        using var worldLifetime = TileVersionReads.Open(document);
        using var read = Read(document, catalogs);
        var map = TileBakeAdapter.Bake(read, 2);
        using var mapMirror = map.StartNativeMirror();
        List<ulong> leases = [];

        ulong first = Adopted(read);
        TileBakeAdapter.Bake(read, 2);
        Assert.Equal("planes", Refused<ArgumentException>(read, world => TileBakeAdapter.Bake(world, 3)).ParamName);
        Edit();
        map.Install(TileBakeAdapter.Prepare(read, map, Seam, 0)!);
        Edit();
        Refused<ArgumentOutOfRangeException>(read, world => TileBakeAdapter.Prepare(world, map, Seam, 2));
        ulong last = Adopted(read);
        Assert.True(last > first + 1);
        for (ulong token = first; token <= last; token++)
            Assert.Equal((int)KHAOZ_ERROR_STALE_HANDLE, khaoz_tiles_release_collision(token));

        var batch = TileBakeAdapter.Prepare(read, map, Seam, 0)!;
        mapMirror.Dispose();
        khaoz_worldstore_change_counts counts;
        foreach (ulong lease in leases)
            Assert.Equal((int)KHAOZ_ERROR_STALE_HANDLE, khaoz_worldstore_read_changes(lease, lease, null, 0, &counts));

        // Edits are not tracked any more, so the batch cannot know whether it would undo one.
        Assert.Throws<ObjectDisposedException>(() => map.Install(batch));
        Assert.Equal(Custom, map.Get(1, 1, 0));

        // Publishes the edit, so the next rebake borrows the lease that is listed here.
        void Edit()
        {
            map.Or(1, 1, 0, Custom);
            using var prior = TileMapMirror.Read(map);
            leases.Add(prior.Borrow(out _));
        }

        static ulong Adopted(in TileVersionHold world)
        {
            using var result = TileStoreHandle.AdoptCollision(TileBakeParityTests.Bake(world, out _));
            return result.Borrow(token => token);
        }
    }

    [NativeFact]
    public void InstallAllocatesNothingOnceTheMapHasRoom()
    {
        var document = Soiled(Home, West);
        var catalogs = Catalogs();
        using var worldLifetime = TileVersionReads.Open(document);
        var map = TileCollisionBaker.Bake(document, catalogs);
        using var mapMirror = map.StartNativeMirror();
        map.Install(Swap(West, South));
        var batch = Swap(South, West);
        Assert.Equal([South, West, Home], batch.Changes.Select(change => change.Region));
        AllocationMeasurement.NoPerCallAllocation("prepared rebake", () => map.Install(batch));
        AssertRows(Stored(TileCollisionBaker.Bake(document, catalogs)), Stored(map));

        TileCollisionBatch Swap(RegionCoord removed, RegionCoord added)
        {
            document.RemoveRegion(removed);
            Soil(document, added);
            map.Or(1, 1, 0, Custom);
            using var read = Read(document, catalogs);
            return TileBakeAdapter.Prepare(read, map, Seam, 0)!;
        }
    }

    [NativeFact]
    public void PublishingAndRestoringAnEditAllocateNothing()
    {
        var document = Soiled(Home, West);
        var catalogs = Catalogs();
        using var worldLifetime = TileVersionReads.Open(document);
        TileCollisionMap map;
        using (var initial = Read(document, catalogs)) map = TileBakeAdapter.Bake(initial, 2);
        using var mapMirror = map.StartNativeMirror();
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

    [Fact]
    public void MalformedResultsNeverReachTheMap()
    {
        const int stride = 2 * TileCount;
        var map = new TileCollisionMap(2);
        map.EnsureRegion(Home);
        map.EnsureRegion(East);
        map.Or(5, 6, 1, Custom);
        var before = Stored(map);
        var baked = new TileBakedRows(2, [Row(West, 0), Row(East, 1)], new ushort[2 * stride], [Remove(Home), Add(West)]);
        baked.Flags[stride + 3] = (ushort)Later;

        Refuses(baked with { PlaneCount = 1 });
        Refuses(baked with { Flags = new ushort[2 * stride - 1] });
        Refuses(baked with { Flags = new ushort[3 * stride] });
        Refuses(baked with { Regions = [Row(East, 0), Row(West, 1)] });
        Refuses(baked with { Regions = [Row(West, 0), Row(West, 1)] });
        Refuses(baked with { Regions = [Row(West, 1), Row(East, 0)] });
        Refuses(baked with { Regions = [Row(West, 0), Row(East, 1) with { flag_count = TileCount }] });
        Refuses(baked with { Regions = [Row(West, 0)], Flags = new ushort[stride] });
        Refuses(baked with { Operations = [] });
        Refuses(baked with { Operations = [Remove(Home), Remove(South), Add(West)] });
        Refuses(baked with { Operations = [Remove(Home), Add(West), Add(East)] });
        Refuses(baked with { Operations = [Remove(Home) with { action = 0 }, Add(West)] });
        Refuses(baked with { Operations = [Add(West), Remove(Home)] });

        map.Install(TileCollisionBatch.Prepare(map, baked, revision: 0));
        Assert.Equal([West, East], map.Regions);
        Assert.Equal(baked.Flags, Stored(map).Flags);

        void Refuses(TileBakedRows rows)
        {
            Assert.Throws<InvalidDataException>(() => map.Install(TileCollisionBatch.Prepare(map, rows, revision: 0)));
            AssertRows(before, Stored(map));
        }

        static khaoz_tiles_region_coord Key(RegionCoord region) => new() { rx = region.Rx, rz = region.Rz };

        static khaoz_tiles_collision_region Row(RegionCoord region, uint slot) =>
            new() { key = Key(region), flag_offset = slot * stride, flag_count = stride };

        static khaoz_tiles_collision_operation Remove(RegionCoord region) => new() { key = Key(region), action = (byte)KHAOZ_TILES_REMOVE };

        static khaoz_tiles_collision_operation Add(RegionCoord region) => new() { key = Key(region), action = (byte)KHAOZ_TILES_UPSERT };
    }
}
