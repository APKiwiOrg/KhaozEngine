using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Native.Interop.khaoz_tiles_admission_reason;
using static KhaozEngine.Tests.WorldData.TileKeyedCatalogs;
using static KhaozEngine.Tests.WorldData.TileProductFixture;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Compares native walk rows with the values that TileWalkSurfaces places each surface by, and replays the walk steps.</summary>
public sealed unsafe class TileWalkRowsParityTests
{
    private const float W0cOffset = -53.3690071105957f;

    internal readonly record struct Row(khaoz_tiles_walk_row Values, string? Key);

    [NativeFact]
    public void OverhangBelongsToItsOriginalSlot()
    {
        var document = new TileWorldDocument { PlaneCount = 1 };
        using var mirror = document.StartNativeMirror();
        RegionCoord east = new(1, 0);
        foreach (var key in (RegionCoord[])[default, east]) Array.Fill(document.GetOrCreateRegion(key).Planes[0].HeightsOrAlloc(), (short)100);
        document.GetRegion(default)!.Objects.AddRange([
            new() { Id = 1, ArchetypeId = "p", X = 5, Z = 5 }, new() { Id = 2, ArchetypeId = "o", X = 62, Z = 5 }]);
        document.GetRegion(east)!.Objects.Add(new() { Id = 3, ArchetypeId = "p", X = 70, Z = 5 });
        var catalogs = Load(['p', 'o']);
        catalogs.Archetypes["p"].WalkSurfaces = [new() { Height = 0.5f }];
        var pier = catalogs.Archetypes["o"];
        (pier.SizeX, pier.WalkSurfaces) = (2, [null!, new() { Height = 9f, MinX = 1f, MaxX = -1f }, new() { Height = 1f, MinX = -6f, MaxX = 6f }]);

        using var read = Read(document, catalogs);
        var rows = Walk(read, null, null, default, 0, out _);
        Assert.Equal((0u, 0u, 1), Source(rows[0]));
        Assert.Equal([(0u, 0u, 1), (1u, 0u, 0), (1u, 1u, 0), (1u, 2u, 1)], rows.Select(Source));
        Assert.Equal((0u, 0u, 1), Source(Assert.Single(Walk(read, null, null, east, 0, out _))));

        // The live query finds the deck from the next region at the top of its own row.
        Assert.True(TileWalkSurfaces.TryHeightAt(document, catalogs, 68.5f, -5.5f, 0, out float top));
        Assert.Equal(top, rows[^1].Values.top_y);
        Assert.Equal("o", rows[^1].Key);
        Walk(read, document, catalogs, default, 0, out _);
        Walk(read, document, catalogs, east, 0, out _);

        static (uint Slot, uint Surface, int Valid) Source(Row row) => (row.Values.object_slot, row.Values.surface_slot, row.Values.valid);
    }

    [NativeFact]
    public void RowsFollowTheLivePlacementOfEverySurfaceSlot()
    {
        var document = new TileWorldDocument { PlaneCount = 2, TileSize = 1.3f };
        using var mirror = document.StartNativeMirror();
        RegionCoord[] regions = [new(-1, -1), new(0, -1), new(-1, 0), default];
        foreach (var key in regions)
        {
            var plane = document.GetOrCreateRegion(key).Planes[0];
            for (int i = 0; i < TileRegion.TileCount; i++) plane.HeightsOrAlloc()[i] = (short)((i + key.Rx) * 7919 % 900 - 450);
        }

        float?[] extents = [null, -0.7f, 0f, 2.5f, float.NaN, float.NegativeInfinity, float.PositiveInfinity];
        (int SizeX, int SizeZ, float Offset)[] shapes = [(1, 1, 0f), (3, 2, W0cOffset), (2, 1, 45f), (-1, 2, 0f), (1, 4, float.NaN)];
        var catalogs = Load(['a', 'b', 'c', 'd', 'e']);
        for (int i = 0; i < shapes.Length; i++)
        {
            var archetype = catalogs.Archetypes[Id('a' + i)!];
            (archetype.SizeX, archetype.SizeZ, archetype.YawOffsetDegrees) = shapes[i];
            archetype.IsRoof = i % 2 == 0;
            archetype.WalkSurfaces = [];
            for (int slot = 0; slot < 21; slot++)
                archetype.WalkSurfaces.Add(slot % 10 == 9 ? null! : new()
                {
                    Height = slot * 0.3f - 1f, MinX = extents[(slot + i) % 7], MaxX = extents[slot / 3 % 7],
                    MinZ = extents[(slot * 2 + i) % 7], MaxZ = extents[slot * 5 % 7],
                });
        }
        int[] turns = [0, 1, 2, 3, 5, -1, 16777217, int.MinValue];
        string?[] keys = ["a", "b", "c", "d", "e", "q", "A", "", null];
        for (int i = 0; i < 288; i++)
            document.GetRegion(regions[i % 4])!.Objects.Add(new()
            {
                Id = i % 50 - 25, ArchetypeId = keys[i % keys.Length]!, X = i * 7 % 120 - 60, Z = i * 11 % 120 - 60,
                Plane = i % 7 == 0 ? 1 : 0, Rotation = turns[i / 4 % turns.Length],
            });

        var seen = new HashSet<(int Valid, int Plane, bool Turned)>();
        using var read = Read(document, catalogs);
        foreach (var key in regions)
            for (int plane = 0; plane < 2; plane++)
                foreach (var row in Walk(read, document, catalogs, key, plane, out _))
                    seen.Add((row.Values.valid, plane, row.Values.rotated_size_x != catalogs.Archetypes[row.Key!].SizeX));
        Assert.Equal(8, seen.Count);
    }

    [NativeFact]
    public void HeldRowsKeepTheirCatalogThroughEdits()
    {
        var document = Complete();
        var catalogs = Catalogs();
        using var mirror = document.StartNativeMirror();
        var objects = document.GetRegion(default)!.Objects;
        objects.Add(new() { Id = objects[0].Id, ArchetypeId = "oak", X = 9, Z = 9 });

        using var held = Read(document, catalogs);
        var before = Walk(held, document, catalogs, default, 0, out _);
        Assert.Equal([0, 1, 0, 1], before.Select(row => (int)row.Values.valid));
        Assert.Equal(before[1].Values.object_id, before[3].Values.object_id);

        // Tags decide nothing about where a surface lies.
        var oak = catalogs.Archetypes["oak"];
        oak.Tags = ["bridge"];
        objects[0].Tags = ["closed"];
        using (var tagged = Read(document, catalogs))
            Assert.Equal(before.Select(Bytes), Walk(tagged, document, catalogs, default, 0, out _).Select(Bytes));

        oak.IsRoof = true;
        oak.WalkSurfaces!.Insert(0, new() { Height = 7f, MinX = -4f });
        using var edited = Read(document, catalogs);
        var after = Walk(edited, document, catalogs, default, 0, out _);
        Assert.Equal([1, 0, 1, 1, 0, 1], after.Select(row => (int)row.Values.valid));
        Assert.Equal((2u, 1), (after[2].Values.surface_slot, after[2].Values.roof));
        Assert.Equal(before.Select(Bytes), Walk(held, null, null, default, 0, out _).Select(Bytes));

        objects.Insert(1, null!);
        using var holed = Read(document, catalogs);
        Assert.Empty(Walk(holed, document, catalogs, default, 0, out var outcome));
        Assert.Equal(1u, TileProductOutcome.Read(outcome).Index);
        using var bare = Read(document, null);
        Assert.Equal(KHAOZ_TILES_CATALOG_UNAVAILABLE,
            Refused<TileAdmissionException>(bare, read => Walk(read, null, null, default, 0, out _)).Reason);
    }

    [Theory]
    [InlineData(1f, float.NaN, 30f, 2)]
    [InlineData(1f, 4f, -4f, 6)]
    [InlineData(1f, -4f, 0f, 6)]
    [InlineData(1f, 0f, float.PositiveInfinity, 4096)]
    [InlineData(1f, 0f, 4093f, 4095)]
    [InlineData(1f, 0f, 4094.5f, 4096)]
    [InlineData(0.1f, 0f, 0.3f, 6)]
    [InlineData(0f, 0f, 0f, 4096)]
    [InlineData(-1f, 0f, 4f, -2)]
    [InlineData(-1e-30f, 0f, 4f, int.MinValue)]
    public void LiveReachHasTheLimitsOfTheNativeTest(float tileSize, float minX, float maxX, int reach)
    {
        var catalogs = Load(['p']);
        catalogs.Archetypes["p"].WalkSurfaces = [new() { MinX = minX, MaxX = maxX, MinZ = 0f, MaxZ = 0f }];
        Assert.Equal(reach, TileWalkSurfaces.ReachTiles(catalogs, tileSize));
    }

    internal static TileRowFrame Replay(TileCommand command)
    {
        Assert.Equal(WalkRowsOracle.ReadOperation, command.Word(0));
        int queries = 1;
        var scenes = WalkRowsOracle.Scenes(command, ref queries);
        var catalogs = new TileWorldCatalogs();
        var reaches = new Dictionary<ulong, int>();
        return TileWorldReplay.Run(command, scenes, (document, scene) => catalogs = Apply(document, scene, catalogs), Answer, () => catalogs);

        // The reach has no C export, so a held read repeats what the live catalog gave when it was published.
        List<TileRow> Answer(in TileNativeRead read, TileWorldDocument? live)
        {
            if (live is not null) reaches.Add(read.Generation, TileWalkSurfaces.ReachTiles(catalogs, live.TileSize));
            var rows = new List<TileRow>();
            for (int at = queries; at < command.Payload.Length / sizeof(uint);)
            {
                if (LatticeOracle.Next(command, ref at) == WalkRowsOracle.ReachQuery)
                {
                    rows.Add(new(1, TileFieldType.I32, (uint)reaches[read.Generation]));
                    continue;
                }
                var region = new RegionCoord(LatticeOracle.Next(command, ref at), LatticeOracle.Next(command, ref at));
                var table = Walk(read, live, live is null ? null : catalogs, region, LatticeOracle.Next(command, ref at), out var outcome);
                if (TileProductOutcome.Read(outcome).ToException() is { } error) rows.AddRange(TileOutcomeRows.Failure(error));
                else rows.AddRange([new(2, TileFieldType.U32, (uint)table.Length), .. table.SelectMany(Fields)]);
            }
            return rows;
        }
    }

    /// <summary>Writes a scene over a live document and returns the catalogs that hold its archetypes, the given ones if they list them.</summary>
    internal static TileWorldCatalogs Apply(TileWorldDocument document, WalkRowsOracle.Scene scene, TileWorldCatalogs catalogs)
    {
        catalogs = TilePlacementParityTests.Apply(document, scene.Placed, catalogs);
        foreach (var (archetype, surfaces) in scene.Placed.Archetypes.Zip(scene.Surfaces))
            catalogs.Archetypes[Id(archetype.Key)!].WalkSurfaces = surfaces?.Select(slot => !slot.Filled ? null! : new TileWalkSurface
            {
                Height = slot.Height, MinX = slot.MinX, MaxX = slot.MaxX, MinZ = slot.MinZ, MaxZ = slot.MaxZ,
            }).ToList();
        return catalogs;
    }

    internal static List<TileRow> Fields(Row row)
    {
        var values = row.Values;
        bool valid = values.valid != 0;
        List<TileRow> rows =
        [
            Whole(3, values.region.rx), Whole(4, values.region.rz), Whole(5, values.plane), new(6, TileFieldType.U32, values.object_slot),
            new(7, TileFieldType.U32, values.surface_slot), new(8, TileFieldType.I64, (ulong)values.object_id),
            TileRow.String(9, TileFieldType.RawUtf16LE, row.Key), Whole(10, values.anchor_tile.x), Whole(11, values.anchor_tile.z),
            Whole(12, values.anchor_tile.plane), Whole(13, values.rotated_size_x), Whole(14, values.rotated_size_z),
            new(15, TileFieldType.Bool, values.valid),
        ];
        ReadOnlySpan<float> metres =
        [
            values.mesh_min_x, values.mesh_max_x, values.mesh_min_z, values.mesh_max_z, values.anchor_local_x, values.anchor_local_z,
            values.legacy_world_x, values.legacy_world_z, values.anchor_y, values.local_height, values.top_y, values.cos_yaw, values.sin_yaw,
        ];
        foreach (float value in metres) rows.Add(TileRow.Float((uint)rows.Count + 3, value) with { Present = valid });
        rows.Add(new(29, TileFieldType.Bool, values.roof, Present: valid));
        return rows;

        static TileRow Whole(uint id, int value) => new(id, TileFieldType.I32, (uint)value);
    }

    /// <summary>Sizes and fills on one lease, and compares with the live placement unless there is no document.</summary>
    internal static Row[] Walk(in TileNativeRead read, TileWorldDocument? live, TileWorldCatalogs? catalogs, RegionCoord region, int plane,
        out khaoz_tiles_product_outcome outcome)
    {
        ulong lease = read.ProductLease(out var context);
        int status = Fill(lease, context, region, plane, [], [], out var sizes, out _, out var refusal);
        if (status != (int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY) TileNativeRefusal.ThrowIfFailed(status, refusal);
        var values = new khaoz_tiles_walk_row[sizes.rows_required];
        var text = new byte[sizes.text_required];
        status = Fill(lease, context, region, plane, values, text, out var counts, out var failure, out refusal);
        TileNativeRefusal.ThrowIfFailed(status, refusal);
        Assert.Equal((values.Length, text.Length), ((int)counts.rows_written, (int)counts.text_written));
        outcome = failure;
        Row[] rows = [.. values.Select(value => new Row(value, Text(text, value.archetype_key)))];
        if (live is not null) TileCellsParityTests.AssertLive(() => AssertRows(LiveRows(live, catalogs!, region, plane), rows), failure);
        return rows;
    }

    private static void AssertRows(List<Row> expected, Row[] rows)
    {
        Assert.Equal(expected.Count, rows.Length);
        foreach (var (wanted, row) in expected.Zip(rows))
        {
            Assert.Equal(Fields(wanted), Fields(row));
            if (row.Values.valid == 0) Assert.Equal(Bytes(wanted), Bytes(row));
        }
    }

    /// <summary>The object and surface loops of TileWalkSurfaces, with the values it tests a point against.</summary>
    internal static List<Row> LiveRows(TileWorldDocument live, TileWorldCatalogs catalogs, RegionCoord key, int plane)
    {
        var rows = new List<Row>();
        if ((uint)plane >= (uint)live.PlaneCount || TileWalkSurfaces.ReachTiles(catalogs, live.TileSize) < 0 ||
            live.GetRegion(key) is not { } region) return rows;
        for (int slot = 0; slot < region.Objects.Count; slot++)
        {
            var placed = region.Objects[slot];
            if (placed.Plane != plane || catalogs.Archetype(placed.ArchetypeId) is not { WalkSurfaces: { Count: > 0 } surfaces } archetype) continue;
            var (sizeX, sizeZ) = TileFootprint.Rotated(archetype, placed.Rotation);
            float halfX = archetype.SizeX * live.TileSize * 0.5f, halfZ = archetype.SizeZ * live.TileSize * 0.5f;
            for (int s = 0; s < surfaces.Count; s++)
            {
                var row = new khaoz_tiles_walk_row
                {
                    object_id = placed.Id, region = new() { rx = key.Rx, rz = key.Rz }, plane = plane, object_slot = (uint)slot, surface_slot = (uint)s,
                    anchor_tile = new() { x = placed.X, z = placed.Z, plane = plane }, rotated_size_x = sizeX, rotated_size_z = sizeZ,
                };
                if (surfaces[s] is { } surface)
                {
                    (float minX, float maxX) = (surface.MinX ?? -halfX, surface.MaxX ?? halfX);
                    (float minZ, float maxZ) = (surface.MinZ ?? -halfZ, surface.MaxZ ?? halfZ);
                    if (minX <= maxX && minZ <= maxZ)
                    {
                        var anchor = TileObjectPlacement.AnchorPosition(live, archetype, placed);
                        TileObjectPlacement.PlanarBasis(archetype, placed.Rotation, out row.cos_yaw, out row.sin_yaw);
                        (row.mesh_min_x, row.mesh_max_x, row.mesh_min_z, row.mesh_max_z) = (minX, maxX, minZ, maxZ);
                        row.anchor_local_x = ((long)placed.X - key.OriginX + sizeX / 2f) * live.TileSize;
                        row.anchor_local_z = -((long)placed.Z - key.OriginZ + sizeZ / 2f) * live.TileSize;
                        (row.legacy_world_x, row.anchor_y, row.legacy_world_z) = (anchor.X, anchor.Y, anchor.Z);
                        (row.local_height, row.top_y) = (surface.Height, anchor.Y + surface.Height);
                        (row.roof, row.valid) = ((byte)(archetype.IsRoof ? 1 : 0), 1);
                    }
                }
                rows.Add(new(row, placed.ArchetypeId));
            }
        }
        return rows;
    }

    private static int Fill(ulong lease, khaoz_tiles_read_context context, RegionCoord region, int plane, khaoz_tiles_walk_row[] rows,
        byte[] text, out khaoz_tiles_walk_counts counts, out khaoz_tiles_product_outcome outcome, out khaoz_tiles_refusal refusal)
    {
        fixed (khaoz_tiles_walk_row* values = rows)
        fixed (byte* units = text)
        fixed (khaoz_tiles_walk_counts* sizes = &counts)
        fixed (khaoz_tiles_product_outcome* failure = &outcome)
        fixed (khaoz_tiles_refusal* denial = &refusal)
        {
            var buffers = new khaoz_tiles_walk_buffers
            {
                rows = values, row_capacity = (uint)rows.Length, text = units, text_capacity = (uint)text.Length,
            };
            return khaoz_tiles_read_walk_rows(lease, &context, new() { rx = region.Rx, rz = region.Rz }, plane, &buffers, sizes, failure, denial);
        }
    }

    internal static string? Text(byte[] text, khaoz_tiles_text_range range)
    {
        if (range.present == 0) return null;
        Assert.Equal((0u, 0u), (range.offset_bytes % 2, range.length_bytes % 2));
        return new(MemoryMarshal.Cast<byte, char>(text.AsSpan((int)range.offset_bytes, (int)range.length_bytes)));
    }

    /// <summary>The raw values without the place of the key, which depends on the other rows.</summary>
    private static byte[] Bytes(Row row)
    {
        var values = row.Values with { archetype_key = default };
        return MemoryMarshal.AsBytes(new ReadOnlySpan<khaoz_tiles_walk_row>(in values)).ToArray();
    }
}
