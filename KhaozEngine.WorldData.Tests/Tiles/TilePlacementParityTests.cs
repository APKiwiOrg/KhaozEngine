using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Native;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_tiles_admission_reason;
using static KhaozEngine.Native.Interop.khaoz_tiles_outcome_field;
using static KhaozEngine.Native.Interop.khaoz_tiles_outcome_kind;
using static KhaozEngine.Native.Interop.khaoz_tiles_outcome_parameter;
using static KhaozEngine.Native.Interop.khaoz_tiles_placement_mode;
using static KhaozEngine.Tests.WorldData.TileKeyedCatalogs;
using static KhaozEngine.Tests.WorldData.TileProductFixture;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Compares native object placement with the live TileObjectPlacement, and replays the placement steps.</summary>
public sealed unsafe class TilePlacementParityTests
{
    private const float W0cOffset = -53.3690071105957f;

    [NativeFact]
    public void MatrixKeepsUnsnappedPortableYaw()
    {
        const uint one = 0x3f800000;
        var document = new TileWorldDocument { PlaneCount = 1 };
        using var lifetime = TileVersionReads.Open(document);
        document.GetOrCreateRegion(default);
        document.SetCornerHeightCm(5, 8, 0, 200);
        document.SetCornerHeightCm(5, 9, 0, 200);
        using var read = Read(document, null);

        AssertTurn(read, 0, 0f, one, 0, 0, [0, 0, 0, one]);
        AssertTurn(read, 1, 0f, 0xb33bbd2e, 0xbf800000, one, [0, 0, 0, one]);
        AssertTurn(read, 2, 0f, 0xbf800000, 0x33bbbd2e, 0xb3bbbd2e, [0, 0, 0, one]);
        AssertTurn(read, 0, W0cOffset, 0x3f18bea6, 0x3f4d704d, 0xbf4d704d, [0, 0x3ee5ed78, 0, 0x3f64bbf3]);
        AssertTurn(read, 0, 106.7380142211914f, 0xbe937436, 0xbf752758, 0x3f752758, [0x80000000, 0xbf4d704d, 0x80000000, 0x3f18bea6]);

        void AssertTurn(in TileVersionHold world, int rotation, float offset, uint cos, uint sin, uint minusSin, uint[] orientation)
        {
            var row = Place(world, document, null, Supplied(1, 1, offset, new(4, 8, 0), rotation, default), out _);
            Assert.Equal([cos, 0, minusSin, 0, 0, one, 0, 0, sin, 0, cos, 0, Bits(4.5f), one, Bits(-8.5f), one], AllBits(row.local_to_world));
            Assert.Equal(orientation, AllBits(row.orientation));
        }
    }

    [NativeFact]
    public void SuppliedPlacementsFollowTheLiveOnesAtEveryTurnAndOffset()
    {
        const float limit = 90f * 1e15f;
        var document = new TileWorldDocument { PlaneCount = 2, TileSize = 1.3f };
        using var lifetime = TileVersionReads.Open(document);
        foreach (var key in (RegionCoord[])[new(-1, -1), new(0, -1), new(-1, 0), default])
        {
            var plane = document.GetOrCreateRegion(key).Planes[0];
            for (int i = 0; i < TileRegion.TileCount; i++) plane.HeightsOrAlloc()[i] = (short)((i + key.Rx) * 7919 % 900 - 450);
        }

        int[] turns = [0, 1, 2, 3, 4, 5, -1, -2, -3, 16777217, int.MaxValue, int.MinValue];
        float[] offsets = [0f, -0f, 90f, -360f, 45f, W0cOffset, 1e-6f, float.Epsilon, MathF.BitDecrement(limit), limit, -limit,
            float.MaxValue, float.PositiveInfinity, float.NegativeInfinity, float.NaN];
        var seen = new HashSet<(bool Snapped, bool Swapped, int Plane)>();
        using var read = Read(document, null);
        for (int i = 0; i < turns.Length * offsets.Length; i++)
        {
            (int sizeX, int sizeZ) = (i % 3 + 1, i % 4 + 1);
            TileCoord tile = new(i * 7 % 120 - 60, i * 11 % 120 - 60, i % 2), origin = new(tile.X - i % 5, tile.Z + i % 9, 0);
            var row = Place(read, document, null, Supplied(sizeX, sizeZ, offsets[i / turns.Length], tile, turns[i % turns.Length], origin), out _);
            seen.Add((row.orientation[3] == 1f, (row.rotation & 1) != 0, tile.Plane));
            AssertRebased(document.TileSize, row, sizeX, sizeZ, origin);
        }
        Assert.Equal(8, seen.Count);

        // This turn and this offset add up to the limit exactly. Eight turns less is the next whole count that a double holds.
        const int limitTurn = -1530494976;
        const float limitOffset = 232831f * 4294967296f * 90f;
        Assert.Equal(1e15, (limitTurn * 90.0 + limitOffset) / 90.0);
        Assert.NotEqual(1f, Place(read, document, null, Supplied(1, 1, limitOffset, default, limitTurn, default), out _).orientation[3]);
        Assert.Equal(1f, Place(read, document, null, Supplied(1, 1, limitOffset, default, limitTurn - 8, default), out _).orientation[3]);

        document.TileSize = 1e38f;
        using var vast = Read(document, null);
        var far = Place(vast, document, null, Supplied(1, 1, 0f, new(9, -1, 0), 1, default), out _);
        Assert.Equal((float.PositiveInfinity, float.NaN, 5e37f), (far.anchor.x, far.anchor.y, far.anchor.z));
        Assert.Equal([float.NaN, float.NaN, 1f, 0f], [far.local_to_world[0], far.local_to_world[1], far.local_to_world[2], far.local_to_world[3]]);
        var centred = Place(vast, document, null, Supplied(2, 2, 0f, new(-1, -1, 0), 0, default), out _);
        Assert.Equal((0u, 0x80000000), (Bits(centred.anchor.x), Bits(centred.anchor.z)));
        Assert.Equal(0u, Bits(centred.local_to_world[14]));

        // The live planar anchor has no origin, so the object moves instead.
        static void AssertRebased(float tileSize, in khaoz_tiles_placement_row row, int sizeX, int sizeZ, TileCoord origin)
        {
            var moved = new TileObject { X = row.anchor_tile.x - origin.X, Z = row.anchor_tile.z - origin.Z, Rotation = row.rotation };
            TileObjectPlacement.AnchorPlanar(tileSize, new() { SizeX = sizeX, SizeZ = sizeZ }, moved, out float x, out float z);
            Assert.Equal((Bits(x), Bits(z)), (Bits(row.anchor_local_x), Bits(row.anchor_local_z)));
        }
    }

    [NativeFact]
    public void AttachedPlacementsFollowTheirSlotThroughCatalogEdits()
    {
        const int rawTurn = -7;
        var document = Complete();
        var catalogs = Catalogs();
        using var lifetime = TileVersionReads.Open(document);
        var objects = document.GetRegion(default)!.Objects;
        objects[0].Rotation = rawTurn;
        objects.AddRange([new() { Id = long.MinValue, ArchetypeId = "Oak", X = 3, Z = 4 }, new() { ArchetypeId = "oak", Plane = 2 }]);
        khaoz_tiles_placement_desc first = Attached(default, 0, new(1, 2, 0)), unknown = Attached(default, 1, default);
        khaoz_tiles_placement_desc unloaded = Attached(new(0, 1), 6, default);

        using var held = Read(document, catalogs);
        var before = Place(held, document, catalogs, first, out _);
        Assert.Equal((100L, rawTurn, 1, 2), (before.object_id, before.rotation, before.rotated_size_x, before.rotated_size_z));
        Assert.Equal(rawTurn, held.CopyRegion(default).Objects[0].Rotation);
        Assert.Equal((1, 0), (before.resolved, before.roof));

        var oak = catalogs.Archetypes["oak"];
        (oak.SizeZ, oak.YawOffsetDegrees, oak.IsRoof) = (4, W0cOffset, true);
        using var edited = Read(document, catalogs);
        var after = Place(edited, document, catalogs, first, out _);
        Assert.Equal((1, 1, 4, 2), (after.resolved, after.roof, after.rotated_size_x, after.rotated_size_z));
        Assert.NotEqual(before.yaw_radians, after.yaw_radians);
        Assert.Equal(Bytes(before), Bytes(Place(held, null, null, first, out _)));

        // The values of the request win over the edited archetype that its object names.
        var detached = Place(edited, document, catalogs, Supplied(2, 1, 0f, objects[0].Coord, rawTurn, new(1, 2, 0)), out _);
        (before.object_id, before.has_object) = (0, 0);
        Assert.Equal(Bytes(before), Bytes(detached));

        var miss = Place(edited, document, catalogs, unknown, out _);
        Assert.Equal((long.MinValue, 1, 0), (miss.object_id, miss.has_object, miss.resolved));
        miss = Place(edited, document, catalogs, unloaded, out _);
        Assert.Equal(Bytes(new() { region = unloaded.region, object_slot = 6 }), Bytes(miss));

        Fails(edited, 2, new(KHAOZ_TILES_OUTCOME_ARGUMENT_OUT_OF_RANGE, KHAOZ_TILES_PARAMETER_PLANE, KHAOZ_TILES_OUTCOME_FIELD_NONE)
        { Plane = 2 }, document);
        // No live read takes a slot, so nothing shows how it fails past the end.
        foreach (uint slot in (uint[])[3, 1u << 31, uint.MaxValue])
            Fails(edited, slot, new(KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE, KHAOZ_TILES_PARAMETER_NONE, KHAOZ_TILES_OUTCOME_FIELD_OBJECTS)
            { Region = default(RegionCoord), Index = slot }, null);

        TileNativeWorld.Of(document).End();
        using var bare = Read(document, null);
        Assert.Equal(1, Place(bare, document, null, Supplied(2, 1, 0f, default, 0, default), out _).resolved);
        Assert.Equal(KHAOZ_TILES_CATALOG_UNAVAILABLE,
            Refused<TileAdmissionException>(bare, read => Place(read, null, null, first, out _)).Reason);

        void Fails(in TileVersionHold read, uint slot, TileProductOutcome expected, TileWorldDocument? live)
        {
            Assert.Equal(Bytes(default), Bytes(Place(read, live, catalogs, Attached(default, slot, default), out var outcome)));
            Assert.Equal(expected, TileProductOutcome.Read(outcome));
        }
    }

    internal static TileRowFrame Replay(TileCommand command)
    {
        Assert.Equal(PlacementOracle.PlaceOperation, command.Word(0));
        int queries = 1;
        var scenes = PlacementOracle.Scenes(command, ref queries);
        var catalogs = new TileWorldCatalogs();
        return TileWorldReplay.Run(command, scenes, (document, scene) => catalogs = Apply(document, scene, catalogs),
            (in read, live) => Answer(read, command, queries, live, catalogs), () => catalogs);
    }

    /// <summary>Writes a scene over a live document and returns the catalogs that hold its archetypes, the given ones if they list them.</summary>
    internal static TileWorldCatalogs Apply(TileWorldDocument document, PlacementOracle.Scene scene, TileWorldCatalogs catalogs)
    {
        TileCellsParityTests.Apply(document, scene.World);
        foreach (var (region, placed) in scene.World.Heights.Regions.Zip(scene.Objects))
        {
            var objects = document.GetRegion(new(region.Coord.Rx, region.Coord.Rz))!.Objects;
            objects.Clear();
            objects.AddRange(placed.Select(item => item.Words is null ? TileUnbuildableSteps.EmptySlot() : new TileObject
            {
                Id = item.Id, ArchetypeId = Id(item.Key)!, X = item.X, Z = item.Z, Plane = item.Plane, Rotation = item.Rotation,
            }));
        }
        catalogs = KeepOrLoad(catalogs, [.. scene.Archetypes.Select(archetype => archetype.Key)]);
        foreach (var archetype in scene.Archetypes)
        {
            var live = catalogs.Archetypes[Id(archetype.Key)!];
            (live.SizeX, live.SizeZ, live.YawOffsetDegrees, live.IsRoof) =
                (archetype.SizeX, archetype.SizeZ, archetype.YawOffset, archetype.Roof);
        }
        return catalogs;
    }

    private static List<TileRow[]> Answer(in TileVersionHold read, TileCommand command, int at, TileWorldDocument? live, TileWorldCatalogs catalogs)
    {
        var rows = new List<TileRow[]>();
        while (at < command.Payload.Length / sizeof(uint))
        {
            var query = PlacementOracle.ReadQuery(command, ref at);
            var (archetype, placed, origin) = (query.Archetype, query.Object, new TileCoord(query.OriginX, query.OriginZ, 0));
            var asked = query.Attached
                ? Attached(new(query.Region.Rx, query.Region.Rz), (uint)query.Slot, origin)
                : Supplied(archetype.SizeX, archetype.SizeZ, archetype.YawOffset, new(placed.X, placed.Z, placed.Plane), placed.Rotation, origin);
            var row = Place(read, live, catalogs, asked, out var outcome);
            rows.Add(TileProductOutcome.Read(outcome).ToException() is { } error
                ? TileOutcomeRows.Failure(error) : [.. Fields(row, query.Attached)]);
        }
        return rows;
    }

    internal static List<TileRow> Fields(khaoz_tiles_placement_row row, bool attached)
    {
        bool resolved = row.resolved != 0;
        List<TileRow> rows =
        [
            new(1, TileFieldType.Bool, row.resolved), Whole(2, row.region.rx, attached), Whole(3, row.region.rz, attached),
            new(4, TileFieldType.U32, row.object_slot, Present: attached), new(5, TileFieldType.I64, (ulong)row.object_id, Present: attached),
            Whole(6, row.anchor_tile.x, true), Whole(7, row.anchor_tile.z, true), Whole(8, row.anchor_tile.plane, true),
            Whole(9, row.rotation, true), Whole(10, row.rotated_size_x, resolved), Whole(11, row.rotated_size_z, resolved),
            new(12, TileFieldType.Bool, row.roof, Present: attached && resolved),
        ];
        ReadOnlySpan<float> matrix = row.local_to_world, orientation = row.orientation;
        ReadOnlySpan<float> values =
        [
            row.yaw_radians, row.cos_yaw, row.sin_yaw, row.anchor.x, row.anchor.y, row.anchor.z, row.anchor_local_x, row.anchor_local_z,
            .. matrix, .. orientation,
        ];
        foreach (float value in values) rows.Add(TileRow.Float((uint)rows.Count + 1, value) with { Present = resolved });
        return rows;

        static TileRow Whole(uint id, int value, bool present) => new(id, TileFieldType.I32, (uint)value, Present: present);
    }

    /// <summary>The native row, compared with the live placement unless there is no document. Its yaw also comes from the yaw call.</summary>
    internal static khaoz_tiles_placement_row Place(in TileVersionHold read, TileWorldDocument? live, TileWorldCatalogs? catalogs,
        khaoz_tiles_placement_desc asked, out khaoz_tiles_product_outcome outcome)
    {
        ulong lease = read.ProductLease(out var context);
        var request = asked;
        khaoz_tiles_placement_row row;
        khaoz_tiles_product_outcome failure;
        khaoz_tiles_refusal refusal;
        int status = khaoz_tiles_place_object(lease, &context, &request, &row, &failure, &refusal);
        TileNativeRefusal.ThrowIfFailed(status, refusal);
        outcome = failure;
        var answer = row;
        if (live is not null)
            TileCellsParityTests.AssertLive(() =>
            {
                var expected = LiveRow(live, catalogs, asked, out var archetype);
                bool attached = Mode(asked) == KHAOZ_TILES_PLACEMENT_ATTACHED;
                Assert.Equal(Fields(expected, attached), Fields(answer, attached));
                Assert.Equal((expected.has_object, expected.roof, 0), (answer.has_object, answer.roof, answer.reserved));
                if (archetype is not null)
                    Assert.Equal(TileRow.Float(0, expected.yaw_radians), TileRow.Float(0, Yaw(expected.rotation, archetype.YawOffsetDegrees)));
            }, failure);
        return answer;
    }

    private static float Yaw(int rotation, float offset)
    {
        var request = new khaoz_tiles_yaw_desc
        {
            byte_size = (uint)sizeof(khaoz_tiles_yaw_desc), abi_version = KHAOZ_NATIVE_ABI_VERSION, rotation = rotation, yaw_offset_degrees = offset,
        };
        float yaw;
        khaoz_tiles_refusal refusal;
        TileNativeRefusal.ThrowIfFailed(khaoz_tiles_yaw_radians(&request, &yaw, &refusal), refusal);
        return yaw;
    }

    internal static khaoz_tiles_placement_row LiveRow(TileWorldDocument live, TileWorldCatalogs? catalogs, khaoz_tiles_placement_desc asked,
        out TileObjectArchetype? archetype)
    {
        var row = new khaoz_tiles_placement_row { region = asked.region, object_slot = asked.object_slot };
        archetype = new() { SizeX = asked.size_x, SizeZ = asked.size_z, YawOffsetDegrees = asked.yaw_offset_degrees };
        var tile = asked.anchor_tile;
        var placed = new TileObject { X = tile.x, Z = tile.z, Plane = tile.plane, Rotation = asked.rotation };
        if (Mode(asked) == KHAOZ_TILES_PLACEMENT_ATTACHED)
        {
            archetype = null;
            if (live.GetRegion(new(asked.region.rx, asked.region.rz)) is not { } region) return row;
            placed = region.Objects[(int)asked.object_slot];
            archetype = catalogs!.Archetype(placed.ArchetypeId);
            (row.object_id, row.has_object) = (placed.Id, 1);
        }
        row.anchor_tile = Coord(placed.Coord);
        row.rotation = placed.Rotation;
        if (archetype is null) return row;

        row.resolved = 1;
        row.roof = archetype.IsRoof ? (byte)1 : (byte)0;
        (row.rotated_size_x, row.rotated_size_z) = TileFootprint.Rotated(archetype, placed.Rotation);
        row.yaw_radians = TileObjectPlacement.YawRadians(archetype, placed.Rotation);
        ReferencePlanarBasis(archetype, placed.Rotation, row.yaw_radians, out row.cos_yaw, out row.sin_yaw);
        var anchor = TileObjectPlacement.AnchorPosition(live, archetype, placed);
        row.anchor = new() { x = anchor.X, y = anchor.Y, z = anchor.Z };
        row.anchor_local_x = ((long)placed.X - asked.origin_x + row.rotated_size_x / 2f) * live.TileSize;
        row.anchor_local_z = -((long)placed.Z - asked.origin_z + row.rotated_size_z / 2f) * live.TileSize;
        var matrix = TileObjectPlacement.LocalToWorld(live, archetype, placed);
        MemoryMarshal.Cast<Matrix4x4, float>(new ReadOnlySpan<Matrix4x4>(in matrix)).CopyTo(row.local_to_world);
        // Both callers of the live orientation give a box that already turned its sizes the identity.
        bool quarterTurn = (row.cos_yaw == 0f && MathF.Abs(row.sin_yaw) == 1f) || (row.sin_yaw == 0f && MathF.Abs(row.cos_yaw) == 1f);
        var turn = quarterTurn ? Quaternion.Identity : PortableTurn.Orientation(row.yaw_radians);
        MemoryMarshal.Cast<Quaternion, float>(new ReadOnlySpan<Quaternion>(in turn)).CopyTo(row.orientation);
        return row;
    }

    internal static void ReferencePlanarBasis(TileObjectArchetype archetype, int rotation, float yawRadians,
        out float cos, out float sin)
    {
        double turn = rotation * (double)TileObjectPlacement.DegreesPerRotation + archetype.YawOffsetDegrees;
        double quarters = turn / TileObjectPlacement.DegreesPerRotation;
        if (quarters == Math.Floor(quarters) && Math.Abs(quarters) < 1e15)
        {
            int quarter = (int)(((long)quarters % 4 + 4) % 4);
            (cos, sin) = quarter switch
            {
                0 => (1f, 0f),
                1 => (0f, -1f),
                2 => (-1f, 0f),
                _ => (0f, 1f),
            };
            return;
        }
        (sin, cos) = PortableTurn.SinCos(yawRadians);
    }

    private static khaoz_tiles_placement_desc Supplied(int sizeX, int sizeZ, float offset, TileCoord tile, int rotation, TileCoord origin) =>
        Desc(KHAOZ_TILES_PLACEMENT_SUPPLIED, origin) with
        {
            anchor_tile = Coord(tile), size_x = sizeX, size_z = sizeZ, rotation = rotation, yaw_offset_degrees = offset,
        };

    internal static khaoz_tiles_placement_desc Attached(RegionCoord region, uint slot, TileCoord origin) =>
        Desc(KHAOZ_TILES_PLACEMENT_ATTACHED, origin) with { region = new() { rx = region.Rx, rz = region.Rz }, object_slot = slot };

    private static khaoz_tiles_placement_desc Desc(khaoz_tiles_placement_mode mode, TileCoord origin) => new()
    {
        byte_size = (uint)sizeof(khaoz_tiles_placement_desc), abi_version = KHAOZ_NATIVE_ABI_VERSION, mode = (byte)mode,
        origin_x = origin.X, origin_z = origin.Z,
    };

    private static khaoz_tiles_placement_mode Mode(in khaoz_tiles_placement_desc asked) => (khaoz_tiles_placement_mode)asked.mode;

    private static khaoz_tiles_tile_coord Coord(TileCoord tile) => new() { x = tile.X, z = tile.Z, plane = tile.Plane };

    private static byte[] Bytes(khaoz_tiles_placement_row row) => MemoryMarshal.AsBytes(new ReadOnlySpan<khaoz_tiles_placement_row>(in row)).ToArray();

    private static uint Bits(float value) => BitConverter.SingleToUInt32Bits(value);

    private static uint[] AllBits(ReadOnlySpan<float> values) => MemoryMarshal.Cast<float, uint>(values).ToArray();
}
