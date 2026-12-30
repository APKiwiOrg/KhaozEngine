using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Native.Interop.khaoz_tiles_outcome_field;
using static KhaozEngine.Native.Interop.khaoz_tiles_outcome_kind;
using static KhaozEngine.Native.Interop.khaoz_tiles_outcome_parameter;
using static KhaozEngine.Tests.WorldData.TileKeyedCatalogs;
using static KhaozEngine.Tests.WorldData.TileMapParityTests;
using static KhaozEngine.Tests.WorldData.TileProductFixture;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Compares native full bakes with the shipping TileCollisionBaker, and replays the bake steps.</summary>
public sealed unsafe class TileBakeParityTests
{
    private const int Size = TileRegion.Size, TileCount = TileRegion.TileCount;

    /// <summary>The copied map and the changes that the result reports, in order.</summary>
    internal sealed record BakedRows(MapRows Map, Operation[] Operations);

    internal readonly record struct Operation(khaoz_tiles_action Action, RegionCoord Key);

    /// <summary>One native result, which needs neither the read nor the document it came from.</summary>
    internal sealed class Baked(ulong token) : IDisposable
    {
        internal ulong Token => token;

        internal BakedRows Copy()
        {
            int sized = Fill(token, [], [], [], out var sizes, out _);
            Assert.Equal((int)(sizes.regions_required == 0 ? KHAOZ_OK : KHAOZ_ERROR_INSUFFICIENT_CAPACITY), sized);
            var regions = new khaoz_tiles_collision_region[sizes.regions_required];
            var flags = new ushort[sizes.flags_required];
            var operations = new khaoz_tiles_collision_operation[sizes.operations_required];
            Assert.Equal((int)KHAOZ_OK, Fill(token, regions, flags, operations, out var counts, out var refusal));
            Assert.Equal(default, refusal);
            Assert.Equal((sizes.regions_required, sizes.flags_required, sizes.operations_required),
                (counts.regions_written, counts.flags_written, counts.operations_written));
            uint stride = (uint)(counts.plane_count * TileCount);
            Assert.Equal(regions.Select((_, slot) => ((uint)slot * stride, stride)), regions.Select(row => (row.flag_offset, row.flag_count)));
            return new(new(counts.plane_count, [.. regions.Select(row => Key(row.key))], flags),
                [.. operations.Select(row => new Operation((khaoz_tiles_action)row.action, Key(row.key)))]);
        }

        public void Dispose() => Assert.Equal((int)KHAOZ_OK, khaoz_tiles_release_collision(token));

        private static RegionCoord Key(khaoz_tiles_region_coord key) => new(key.rx, key.rz);
    }

    [NativeFact]
    public void FullBakeRetainsHiddenGroundAndDropsSpill()
    {
        TileCoord hidden = new(3, 4, 0), blocked = new(4, 4, 0), empty = new(5, 4, 0), edge = new(Size - 1, 9, 0);
        var document = new TileWorldDocument { PlaneCount = 1 };
        var catalogs = Catalogs();
        document.GetOrCreateRegion(default).Planes[0].UnderlayOrAlloc().Fill((ushort)9);
        document.SetUnderlay(empty.X, empty.Z, 0, 0);
        document.SetSettings(hidden.X, hidden.Z, 0, TileSettings.NoDraw);
        document.SetSettings(blocked.X, blocked.Z, 0, TileSettings.Blocked);
        document.AddObject("oak", edge.X, edge.Z, 0, rotation: 0);
        var live = TileCollisionBaker.Bake(document, catalogs);

        Baked held;
        using (TileVersionReads.Open(document))
        using (var read = Read(document, catalogs))
            held = new(Bake(read, out _));
        ulong token = held.Token;
        using (held)
        {
            var copy = held.Copy();
            Assert.Equal(0, copy.Map.At(hidden));
            foreach (var tile in (TileCoord[])[blocked, empty, edge]) Assert.Equal((ushort)TileCollisionFlags.Blocked, copy.Map.At(tile));
            Assert.Equal([default(RegionCoord)], copy.Map.Keys);
            Assert.Equal(3, copy.Map.Flags.Count(bits => bits != 0));
            AssertLive(live, copy);
            AssertRows(TileFrozenCollision.Bake(document, catalogs), held.Copy().Map);
            for (int output = 0; output < 3; output++) AssertShort(held.Token, output);
        }

        Assert.Equal((int)KHAOZ_ERROR_STALE_HANDLE, Fill(token, [], [], [], out var counts, out _));
        Assert.Equal(default, counts);
        Assert.Equal((int)KHAOZ_ERROR_STALE_HANDLE, khaoz_tiles_release_collision(token));
    }

    [NativeFact]
    public void EveryKindAndTurnAlongTheSeamsMatchesTheLiveBake()
    {
        var document = Seams(out var catalogs);
        using var lifetime = TileVersionReads.Open(document);
        var live = TileCollisionBaker.Bake(document, catalogs);
        Assert.Equal(0x1ff, Capture(live).Flags.Aggregate(0, (bits, tile) => bits | tile));
        using var read = Read(document, catalogs);
        using var baked = new Baked(Bake(read, out _));
        AssertLive(live, baked.Copy());
        AssertRows(TileFrozenCollision.Bake(document, catalogs), baked.Copy().Map);
        foreach (var region in document.Regions.Values)
            Assert.Equal(region.Objects.Select(placed => placed.Rotation), read.CopyRegion(region.Coord).Objects.Select(placed => placed.Rotation));
    }

    /// <summary>Four regions around the origin with uneven ground, and every kind and turn on both sides of their borders.</summary>
    internal static TileWorldDocument Seams(out TileWorldCatalogs catalogs)
    {
        var document = new TileWorldDocument { PlaneCount = 2 };
        foreach (var key in (RegionCoord[])[new(0, 0), new(-1, -1), new(0, -1), new(-1, 0)])
        {
            var plane = document.GetOrCreateRegion(key).Planes[0];
            for (int i = 0; i < TileCount; i++)
            {
                plane.UnderlayOrAlloc()[i] = (ushort)(i % 7);
                plane.SettingsOrAlloc()[i] = (byte)(i * 5);
            }
        }

        var kinds = Enum.GetValues<TileCollisionKind>();
        catalogs = Load([.. kinds.Select(kind => (int)kind + 'a')]);
        foreach (var kind in kinds)
        {
            var archetype = catalogs.Archetypes[Id((int)kind + 'a')!];
            (archetype.SizeX, archetype.SizeZ, archetype.CollisionKind) = (2, 3, kind);
        }

        int[] turns = [0, 1, 2, 3, 7, -1, -2, -3, int.MaxValue, int.MinValue];
        for (int i = 0; i < kinds.Length * turns.Length; i++)
        {
            int along = i * 5 % 120 - 60;
            (int X, int Z)[] beside =
                [(-1, along), (0, along), (along, -1), (along, 0), (Size - 1, along), (-Size, along), (along, Size - 1), (along, -Size)];
            foreach (var (x, z) in beside)
                document.AddObject(Id(i % kinds.Length + 'a')!, x, z, i % 2, rotation: 0).Rotation = turns[i / kinds.Length];
        }
        return document;
    }

    [NativeFact]
    public void FailedBakesNameTheirRegionAndLeaveTheWorldReadable()
    {
        const int last = int.MaxValue / Size;
        var document = Complete();
        var catalogs = Catalogs();
        using var lifetime = TileVersionReads.Open(document);
        using var first = Read(document, catalogs);
        using var before = new Baked(Bake(first, out _));
        var held = before.Copy();
        TileCoord moved = new(5, 4, 0);
        Assert.Equal(0, held.Map.At(moved));

        catalogs.Archetypes["oak"].SizeZ = 3;
        using (var edited = Read(document, catalogs))
        using (var after = new Baked(Bake(edited, out _)))
        {
            var copy = after.Copy();
            Assert.Equal((ushort)TileCollisionFlags.Blocked, copy.Map.At(moved));
            AssertLive(TileCollisionBaker.Bake(document, catalogs), copy);
            AssertRows(TileFrozenCollision.Bake(document, catalogs), copy.Map);
            Assert.Equal(held.Map.Flags, before.Copy().Map.Flags);
        }

        document.GetOrCreateRegion(new(last, 0));
        Fails(new(KHAOZ_TILES_OUTCOME_INVALID_OPERATION, KHAOZ_TILES_PARAMETER_NONE, KHAOZ_TILES_OUTCOME_FIELD_X_FAR_EDGE)
        { Region = new(last, 0) });
        Assert.True(document.DetachRegion(new(last, 0)));

        var noPlanes = new TileWorldDocument { PlaneCount = 0 };
        using var invalidOwner = TileVersionReads.Open(noPlanes);
        using var invalid = Read(noPlanes, catalogs);
        Assert.Equal(0UL, Bake(invalid, out var invalidOutcome));
        Assert.Equal(new TileProductOutcome(KHAOZ_TILES_OUTCOME_ARGUMENT_OUT_OF_RANGE, KHAOZ_TILES_PARAMETER_PLANE_COUNT,
            KHAOZ_TILES_OUTCOME_FIELD_NONE), TileProductOutcome.Read(invalidOutcome));
        AssertSameFailure(() => TileCollisionBaker.Bake(noPlanes, catalogs), invalidOutcome);
        Assert.Equal(25, first.CopyRegion(default).Planes[0].Heights![0]);
        using var repaired = Read(document, catalogs);
        using var again = new Baked(Bake(repaired, out _));
        AssertLive(TileCollisionBaker.Bake(document, catalogs), again.Copy());

        void Fails(TileProductOutcome expected)
        {
            using var read = Read(document, catalogs);
            Assert.Equal(0UL, Bake(read, out var outcome));
            Assert.Equal(expected, TileProductOutcome.Read(outcome));
            AssertSameFailure(() => TileCollisionBaker.Bake(document, catalogs), outcome);
            Assert.Equal(25, read.CopyRegion(default).Planes[0].Heights![0]);
            Assert.Equal(document.CornerHeightCm(1, 1, 0), Corner(read, 1, 1));
        }
    }

    internal static TileRowFrame Replay(TileCommand command)
    {
        Assert.Equal(BakeOracle.BakeOperation, command.Word(0));
        int queries = 1;
        var scenes = BakeOracle.Scenes(command, ref queries);
        var catalogs = new TileWorldCatalogs();
        return TileWorldReplay.Run(command, scenes, (document, scene) => catalogs = Apply(document, catalogs, scene),
            (in read, live) => Answer(read, command, queries, live, catalogs), () => catalogs);
    }

    /// <summary>Edits the live world. An archetype that keeps its id is edited too instead of being loaded again.</summary>
    internal static TileWorldCatalogs Apply(TileWorldDocument document, TileWorldCatalogs catalogs, BakeOracle.Scene scene)
    {
        if (scene.World.Heights.PlaneCount < 1)
        {
            foreach (var key in document.Regions.Keys.ToArray()) Assert.True(document.DetachRegion(key));
            document.PlaneCount = scene.World.Heights.PlaneCount;
        }
        else
        {
            TileCellsParityTests.Apply(document, scene.World);
            foreach (var (region, placed) in scene.World.Heights.Regions.Zip(scene.Objects))
            {
                var objects = document.GetRegion(new(region.Coord.Rx, region.Coord.Rz))!.Objects;
                objects.Clear();
                objects.AddRange(placed.Select(item => item.Words is null ? TileUnbuildableSteps.EmptySlot() : new TileObject
                {
                    ArchetypeId = Id(item.Key)!, X = item.X, Z = item.Z, Plane = item.Plane, Rotation = item.Rotation,
                }));
            }
        }
        catalogs = KeepOrLoad(catalogs, [.. scene.Archetypes.Select(archetype => archetype.Key)]);
        foreach (var archetype in scene.Archetypes)
        {
            var live = catalogs.Archetypes[Id(archetype.Key)!];
            (live.SizeX, live.SizeZ, live.CollisionKind) = (archetype.SizeX, archetype.SizeZ, (TileCollisionKind)archetype.Kind);
        }
        return catalogs;
    }

    private static List<TileRow[]> Answer(in TileVersionHold read, TileCommand command, int at, TileWorldDocument? live, TileWorldCatalogs catalogs)
    {
        var rows = new List<TileRow[]>();
        while (at < command.Payload.Length / sizeof(uint))
        {
            Assert.Equal((int)BakeOracle.FullMode, LatticeOracle.Next(command, ref at));
            ulong token = Bake(read, out var outcome);
            if (TileProductOutcome.Read(outcome).ToException() is { } error)
            {
                if (live is not null) AssertSameFailure(() => TileCollisionBaker.Bake(live, catalogs), outcome);
                rows.Add(TileOutcomeRows.Failure(error));
                continue;
            }
            using var baked = new Baked(token);
            var copy = baked.Copy();
            if (live is not null) AssertLive(TileCollisionBaker.Bake(live, catalogs), copy);
            rows.Add([.. Rows(copy)]);
        }
        return rows;
    }

    internal static List<TileRow> Rows(BakedRows baked)
    {
        var (planeCount, keys, flags) = baked.Map;
        List<TileRow> rows = [new(1, TileFieldType.I32, (uint)planeCount), new(2, TileFieldType.U32, (uint)keys.Length)];
        int stride = planeCount * TileCount;
        for (int i = 0; i < keys.Length; i++)
        {
            rows.AddRange([new(3, TileFieldType.I32, (uint)keys[i].Rx), new(4, TileFieldType.I32, (uint)keys[i].Rz)]);
            for (var left = flags.AsSpan(i * stride, stride); !left.IsEmpty;)
            {
                int run = left.IndexOfAnyExcept(left[0]);
                if (run < 0) run = left.Length;
                rows.AddRange([new(5, TileFieldType.U32, (uint)run), new(6, TileFieldType.U16, left[0])]);
                left = left[run..];
            }
        }
        rows.Add(new(7, TileFieldType.U32, (uint)baked.Operations.Length));
        foreach (var (action, key) in baked.Operations)
            rows.AddRange([new(8, TileFieldType.U8, (ulong)action), new(9, TileFieldType.I32, (uint)key.Rx), new(10, TileFieldType.I32, (uint)key.Rz)]);
        return rows;
    }

    internal static void AssertLive(TileCollisionMap live, BakedRows baked)
    {
        var expected = Capture(live);
        Assert.Equal(expected.PlaneCount, baked.Map.PlaneCount);
        Assert.Equal(expected.Keys, baked.Map.Keys);
        Assert.Equal(expected.Keys.Select(key => new Operation(khaoz_tiles_action.KHAOZ_TILES_UPSERT, key)), baked.Operations);
        Assert.Equal(expected.Flags.Length, baked.Map.Flags.Length);
        int stride = expected.PlaneCount * TileCount;
        for (int i = 0; i < expected.Keys.Length; i++)
        {
            // The live map has no tile that reads the storage of a key that wraps. Only the frozen rows cover it.
            if (RegionCoord.Of(expected.Keys[i].OriginX, expected.Keys[i].OriginZ) != expected.Keys[i]) continue;
            var part = new Range(i * stride, (i + 1) * stride);
            Assert.Equal(expected.Flags[part], baked.Map.Flags[part]);
        }
    }

    private static void AssertShort(ulong token, int output)
    {
        const uint canary = 0xa5a5a5a5;
        var room = (int[])[1, TileCount, 1];
        room[output]--;
        var regions = new khaoz_tiles_collision_region[room[0]];
        var flags = new ushort[room[1]];
        var operations = new khaoz_tiles_collision_operation[room[2]];
        Array.Fill(regions, new() { flag_offset = canary });
        Array.Fill(flags, unchecked((ushort)canary));
        Array.Fill(operations, new() { action = unchecked((byte)canary) });
        Assert.Equal((int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY, Fill(token, regions, flags, operations, out var counts, out var refusal));
        Assert.Equal(new khaoz_tiles_collision_counts
        {
            plane_count = 1, regions_required = 1, flags_required = TileCount, operations_required = 1,
        }, counts);
        Assert.Equal(default, refusal);
        Assert.All(regions, row => Assert.Equal(new() { flag_offset = canary }, row));
        Assert.All(flags.Distinct(), bits => Assert.Equal(unchecked((ushort)canary), bits));
        Assert.All(operations, row => Assert.Equal(unchecked((byte)canary), row.action));
    }

    private static khaoz_tiles_collision_request Request() => new()
    {
        byte_size = (uint)sizeof(khaoz_tiles_collision_request), abi_version = KHAOZ_NATIVE_ABI_VERSION,
        mode = (byte)khaoz_tiles_collision_mode.KHAOZ_TILES_COLLISION_FULL,
    };

    internal static ulong Bake(in TileVersionHold read, out khaoz_tiles_product_outcome outcome) => Send(read, Request(), out outcome);

    internal static ulong Bake(ulong lease, khaoz_tiles_read_context context, out khaoz_tiles_product_outcome outcome) =>
        Send(lease, context, Request(), out outcome);

    /// <summary>Rebakes the borrowed map natively. Neither borrow has to outlive the result.</summary>
    internal static ulong Rebake(in TileVersionHold read, in TileMapRead prior, TileRect dirty, int plane, out khaoz_tiles_product_outcome outcome)
    {
        ulong map = prior.Borrow(out var context);
        return Send(read, Request() with
        {
            prior_map = map, prior_context = context, plane = plane, mode = (byte)khaoz_tiles_collision_mode.KHAOZ_TILES_COLLISION_INCREMENTAL,
            dirty = new() { x = dirty.X, z = dirty.Z, width = dirty.Width, height = dirty.Height },
        }, out outcome);
    }

    private static ulong Send(in TileVersionHold read, khaoz_tiles_collision_request request, out khaoz_tiles_product_outcome outcome)
    {
        ulong lease = read.ProductLease(out var context);
        return Send(lease, context, request, out outcome);
    }

    private static ulong Send(ulong lease, khaoz_tiles_read_context context, khaoz_tiles_collision_request request, out khaoz_tiles_product_outcome outcome)
    {
        ulong result;
        khaoz_tiles_product_outcome failure;
        khaoz_tiles_refusal refusal;
        int status = khaoz_tiles_bake_collision(lease, &context, &request, &result, &failure, &refusal);
        TileNativeRefusal.ThrowIfFailed(status, refusal);
        Assert.Equal(failure.kind != 0, result == 0);
        outcome = failure;
        return result;
    }

    private static int Fill(ulong token, khaoz_tiles_collision_region[] regions, ushort[] flags, khaoz_tiles_collision_operation[] operations,
        out khaoz_tiles_collision_counts counts, out khaoz_tiles_refusal refusal)
    {
        fixed (khaoz_tiles_collision_region* regionRows = regions)
        fixed (ushort* flagRows = flags)
        fixed (khaoz_tiles_collision_operation* operationRows = operations)
        fixed (khaoz_tiles_collision_counts* sizes = &counts)
        fixed (khaoz_tiles_refusal* denial = &refusal)
        {
            var buffers = new khaoz_tiles_collision_buffers
            {
                regions = regionRows, region_capacity = (uint)regions.Length, flags = flagRows, flag_capacity = (uint)flags.Length,
                operations = operationRows, operation_capacity = (uint)operations.Length,
            };
            return khaoz_tiles_read_collision(token, &buffers, sizes, denial);
        }
    }

    private static int Corner(in TileVersionHold read, int x, int z)
    {
        ulong lease = read.ProductLease(out var context);
        khaoz_tiles_corner_result corner;
        khaoz_tiles_product_outcome outcome;
        khaoz_tiles_refusal refusal;
        int status = khaoz_tiles_read_corner(lease, &context, new() { x = x, z = z },
            (byte)khaoz_tiles_corner_mode.KHAOZ_TILES_CORNER_LEGACY, &corner, &outcome, &refusal);
        TileProductOutcome.ThrowIfFailed(status, outcome, refusal);
        return corner.legacy.height_cm;
    }
}
