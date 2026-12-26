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
using static KhaozEngine.Native.Interop.khaoz_tiles_collider_kind;
using static KhaozEngine.Native.Interop.khaoz_tiles_outcome_kind;
using static KhaozEngine.Tests.WorldData.TileKeyedCatalogs;
using static KhaozEngine.Tests.WorldData.TileProductFixture;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Checks the order and turn of the native physics rows and their boxes against the live ones, and replays their steps.</summary>
public sealed unsafe class TilePhysicsRowsParityTests
{
    private const float W0cSecond = 106.7380142211914f, Thickness = 0.25f;
    private static readonly uint[] Identity = [0, 0, 0, 0x3f800000];

    internal readonly record struct Rows(khaoz_tiles_authored_row[] Boxes, khaoz_tiles_authored_row[] Decks);

    [NativeFact]
    public void DeckProjectionUsesStablePlacementOrder()
    {
        var document = new TileWorldDocument { PlaneCount = 1 };
        using var mirror = document.StartNativeMirror();
        var region = document.GetOrCreateRegion(default);
        Array.Fill(region.Planes[0].HeightsOrAlloc(), (short)100);
        (long Id, char Key, int X, int Z, int Rotation)[] listed =
            [(7, 'r', 12, 10, 0), (7, 'p', 12, 10, 1), (3, 'p', 12, 10, 0), (9, 'r', 5, 10, 0), (1, 'p', 20, 4, 0), (-2, 'r', 2, 30, 0)];
        foreach (var (id, key, x, z, rotation) in listed)
            region.Objects.Add(new() { Id = id, ArchetypeId = Id(key)!, X = x, Z = z, Rotation = rotation });
        var catalogs = Load(['p', 'r']);
        var (post, ramp) = (catalogs.Archetypes["p"], catalogs.Archetypes["r"]);
        (post.SizeX, post.CollisionKind, post.WalkSurfaces) = (2, TileCollisionKind.Solid, [new() { Height = 0.5f }]);
        post.CollisionBoxes = [new() { MinX = -0.5f, MaxX = 0.5f, MinY = 0.25f, MaxY = 1f, MinZ = -0.5f, MaxZ = 0.5f }];
        (ramp.SizeX, ramp.YawOffsetDegrees, ramp.WalkSurfaces) = (2, W0cSecond, [null!, new() { Height = 1f }]);

        using var read = Read(document, catalogs);
        var (boxes, decks) = Project(read, document, catalogs, default, Thickness, out _);
        Assert.Equal([(4u, 0u, 1L), (3u, 1u, 9L), (2u, 0u, 3L), (0u, 1u, 7L), (1u, 0u, 7L), (5u, 1u, -2L)], decks.Select(Source));
        Assert.Equal([(4u, 0u, 1L), (2u, 0u, 3L), (1u, 0u, 7L)], boxes.Select(Source));

        // Two objects at one place with one id. The first deck keeps its own axes and the second one lies on the world's.
        Assert.Equal([0x80000000, 0xbf4d704d, 0x80000000, 0x3f18bea6], Turn(decks[3]));
        Assert.Equal((1f, 0.5f), (decks[3].half_extents.x, decks[3].half_extents.z));
        Assert.Equal(Identity, Turn(decks[4]));
        Assert.Equal((0.5f, 1f), (decks[4].half_extents.x, decks[4].half_extents.z));

        static (uint ObjectSlot, uint PartSlot, long Id) Source(khaoz_tiles_authored_row row) => (row.object_slot, row.part_slot, row.object_id);
        static uint[] Turn(khaoz_tiles_authored_row row) =>
            [.. ((ReadOnlySpan<float>)row.orientation).ToArray().Select(BitConverter.SingleToUInt32Bits)];
    }

    [NativeFact]
    public void HeldRowsKeepBothPassesThroughEdits()
    {
        var document = Complete();
        var catalogs = Catalogs();
        using var mirror = document.StartNativeMirror();
        var objects = document.GetRegion(default)!.Objects;
        var oak = catalogs.Archetypes["oak"];
        oak.CollisionBoxes = [null!, new() { MinX = -0.25f, MaxX = 0.25f, MinY = 0.5f, MaxY = 2f, MinZ = -0.5f, MaxZ = 0.5f }];

        using var held = Read(document, catalogs);
        var before = Project(held, document, catalogs, default, Thickness, out _);
        Assert.Equal((1u, 1u), (Assert.Single(before.Boxes).part_slot, Assert.Single(before.Decks).part_slot));

        (objects[0].Id, oak.CollisionBoxes[1].MaxY, oak.WalkSurfaces![1].Height) = (long.MinValue, 3f, 4f);
        using (var edited = Read(document, catalogs))
        {
            var (boxes, decks) = Project(edited, document, catalogs, default, Thickness, out _);
            Assert.Equal((long.MinValue, before.Boxes[0].half_extents.y + 0.5f), (boxes[0].object_id, boxes[0].half_extents.y));
            Assert.Equal((long.MinValue, before.Decks[0].centre.y + 2f), (decks[0].object_id, decks[0].centre.y));
        }
        oak.IsRoof = true;
        using (var covered = Read(document, catalogs)) AssertEmpty(Project(covered, document, catalogs, default, Thickness, out _));

        objects.Add(null!);
        using var holed = Read(document, catalogs);
        AssertEmpty(Project(holed, null, null, default, Thickness, out var outcome));
        Assert.Equal((KHAOZ_TILES_OUTCOME_NULL_REFERENCE, 1u), (TileProductOutcome.Read(outcome).Kind, TileProductOutcome.Read(outcome).Index));

        var after = Project(held, null, null, default, Thickness, out _);
        Assert.Equal(before.Boxes.Select(Bytes), after.Boxes.Select(Bytes));
        Assert.Equal(before.Decks.Select(Bytes), after.Decks.Select(Bytes));
        using var bare = Read(document, null);
        Assert.Equal(KHAOZ_TILES_CATALOG_UNAVAILABLE,
            Refused<TileAdmissionException>(bare, read => Project(read, null, null, default, Thickness, out _)).Reason);

        static void AssertEmpty(Rows rows) => Assert.Equal((0, 0), (rows.Boxes.Length, rows.Decks.Length));
    }

    internal static TileRowFrame Replay(TileCommand command)
    {
        Assert.Equal(PhysicsRowsOracle.ReadRowsOperation, command.Word(0));
        int queries = 1;
        var scenes = PhysicsRowsOracle.Scenes(command, ref queries);
        var catalogs = new TileWorldCatalogs();
        return TileWorldReplay.Run(command, scenes, Apply, Answer, () => catalogs);

        void Apply(TileWorldDocument document, PhysicsRowsOracle.Scene scene)
        {
            catalogs = TileWalkRowsParityTests.Apply(document, scene.Walk, catalogs);
            TileBoxParityTests.SetShapes(catalogs, scene.Walk.Placed.Archetypes, scene.Shapes);
        }

        List<TileRow> Answer(in TileNativeRead read, TileWorldDocument? live)
        {
            var rows = new List<TileRow>();
            for (int at = queries; at < command.Payload.Length / sizeof(uint);)
            {
                var query = PhysicsRowsOracle.ReadQuery(command, ref at);
                Assert.Equal(0, query.Plane);
                var (boxes, decks) = Project(read, live, catalogs, new(query.Region.Rx, query.Region.Rz), query.Thickness, out var outcome);
                if (TileProductOutcome.Read(outcome).ToException() is { } error) rows.AddRange(TileOutcomeRows.Failure(error));
                else rows.AddRange([new(1, TileFieldType.U32, (uint)boxes.Length), new(2, TileFieldType.U32, (uint)decks.Length),
                    .. boxes.Concat(decks).SelectMany(Fields)]);
            }
            return rows;
        }
    }

    internal static List<TileRow> Fields(khaoz_tiles_authored_row row)
    {
        List<TileRow> rows =
        [
            new(3, TileFieldType.U8, row.kind), new(4, TileFieldType.I32, (uint)row.region.rx), new(5, TileFieldType.I32, (uint)row.region.rz),
            new(6, TileFieldType.I32, (uint)row.plane), new(7, TileFieldType.U32, row.object_slot), new(8, TileFieldType.U32, row.part_slot),
            new(9, TileFieldType.I64, (ulong)row.object_id),
        ];
        ReadOnlySpan<float> orientation = row.orientation;
        ReadOnlySpan<float> values =
            [row.centre.x, row.centre.y, row.centre.z, row.half_extents.x, row.half_extents.y, row.half_extents.z, .. orientation];
        foreach (float value in values) rows.Add(TileRow.Float((uint)rows.Count + 3, value));
        return rows;
    }

    /// <summary>Sizes and fills on one lease on plane 0, and compares the boxes with the live ones unless there is no document or a failure.</summary>
    internal static Rows Project(in TileNativeRead read, TileWorldDocument? live, TileWorldCatalogs? catalogs, RegionCoord region, float thickness,
        out khaoz_tiles_product_outcome outcome)
    {
        ulong lease = read.ProductLease(out var context);
        int status = Fill(lease, context, region, thickness, new([], []), out var sizes, out _, out var refusal);
        if (status != (int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY) TileNativeRefusal.ThrowIfFailed(status, refusal);
        Rows rows = new(new khaoz_tiles_authored_row[sizes.boxes_required], new khaoz_tiles_authored_row[sizes.decks_required]);
        status = Fill(lease, context, region, thickness, rows, out var counts, out outcome, out refusal);
        TileNativeRefusal.ThrowIfFailed(status, refusal);
        Assert.Equal((rows.Boxes.Length, rows.Decks.Length), ((int)counts.boxes_written, (int)counts.decks_written));
        if (live is not null && outcome.kind == 0) Assert.Equal(LiveBoxes(live, catalogs!, region).Select(Bytes), rows.Boxes.Select(Bytes));
        return rows;
    }

    private static int Fill(ulong lease, khaoz_tiles_read_context context, RegionCoord region, float thickness, Rows rows,
        out khaoz_tiles_authored_counts counts, out khaoz_tiles_product_outcome outcome, out khaoz_tiles_refusal refusal)
    {
        fixed (khaoz_tiles_authored_row* boxes = rows.Boxes, decks = rows.Decks)
        fixed (khaoz_tiles_authored_counts* sizes = &counts)
        fixed (khaoz_tiles_product_outcome* failure = &outcome)
        fixed (khaoz_tiles_refusal* denial = &refusal)
        {
            var buffers = new khaoz_tiles_authored_buffers
            {
                boxes = boxes, decks = decks, box_capacity = (uint)rows.Boxes.Length, deck_capacity = (uint)rows.Decks.Length,
            };
            return khaoz_tiles_read_physics_rows(lease, &context, new() { rx = region.Rx, rz = region.Rz }, 0, thickness, &buffers, sizes, failure,
                denial);
        }
    }

    /// <summary>The box loop of the physics builder, in its order of placed objects.</summary>
    private static List<khaoz_tiles_authored_row> LiveBoxes(TileWorldDocument live, TileWorldCatalogs catalogs, RegionCoord key)
    {
        var rows = new List<khaoz_tiles_authored_row>();
        var corners = TileLoadedCorners.Of(live);
        var objects = live.GetRegion(key)!.Objects;
        foreach (var placed in objects.Where(o => o.Plane == 0).OrderBy(o => o.Z).ThenBy(o => o.X).ThenBy(o => o.Id))
        {
            if (catalogs.Archetype(placed.ArchetypeId) is not { } archetype || !TileCollisionBoxes.Describes(archetype)) continue;
            for (int slot = 0; slot < archetype.CollisionBoxes!.Count; slot++)
            {
                if (!TileCollisionBoxes.TryPlace(live, corners, archetype, placed, archetype.CollisionBoxes[slot], out var box)) continue;
                var row = new khaoz_tiles_authored_row
                {
                    object_id = placed.Id, region = new() { rx = key.Rx, rz = key.Rz }, object_slot = (uint)objects.IndexOf(placed), part_slot = (uint)slot,
                    centre = new() { x = box.Centre.X, y = box.Centre.Y, z = box.Centre.Z },
                    half_extents = new() { x = box.HalfExtents.X, y = box.HalfExtents.Y, z = box.HalfExtents.Z }, kind = (byte)KHAOZ_TILES_COLLIDER_OBJECT,
                };
                var turn = box.Orientation;
                (row.orientation[0], row.orientation[1], row.orientation[2], row.orientation[3]) = (turn.X, turn.Y, turn.Z, turn.W);
                rows.Add(row);
            }
        }
        return rows;
    }

    private static byte[] Bytes(khaoz_tiles_authored_row row) => MemoryMarshal.AsBytes(new ReadOnlySpan<khaoz_tiles_authored_row>(in row)).ToArray();
}
