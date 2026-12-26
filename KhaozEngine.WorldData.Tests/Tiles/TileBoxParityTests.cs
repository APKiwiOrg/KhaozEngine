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
using static KhaozEngine.Native.Interop.khaoz_tiles_outcome_field;
using static KhaozEngine.Native.Interop.khaoz_tiles_outcome_kind;
using static KhaozEngine.Native.Interop.khaoz_tiles_outcome_parameter;
using static KhaozEngine.Native.Interop.khaoz_tiles_placement_mode;
using static KhaozEngine.Tests.WorldData.TileKeyedCatalogs;
using static KhaozEngine.Tests.WorldData.TileProductFixture;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Compares native collision boxes with the live TileCollisionBoxes, and replays the box steps.</summary>
public sealed unsafe class TileBoxParityTests
{
    private const float W0cOffset = -53.3690071105957f;

    [NativeFact]
    public void RaisedBoxSkipsGroundLowering()
    {
        var document = new TileWorldDocument { PlaneCount = 1 };
        using var mirror = document.StartNativeMirror();
        Array.Fill(document.GetOrCreateRegion(default).Planes[0].HeightsOrAlloc(), (short)200);
        document.SetCornerHeightCm(13, 10, 0, 50);
        document.GetRegion(default)!.Objects.Add(new() { Id = 9, ArchetypeId = "p", X = 10, Z = 10 });
        var catalogs = Load(['p']);
        (catalogs.Archetypes["p"].CollisionKind, catalogs.Archetypes["p"].CollisionBoxes) = (TileCollisionKind.Solid,
        [
            new() { MinX = -2f, MaxX = 2f, MinY = 0.25f, MaxY = 1f, MinZ = -0.5f, MaxZ = 0.5f, YawDegrees = 90f },
            null!,
            new() { MinX = -2f, MaxX = 2f, MinY = 0.25f, MaxY = 1f, MinZ = -0.5f, MaxZ = 0.5f },
            new() { MinX = -2f, MaxX = 2f, MinY = 0f, MaxY = 1f, MinZ = -0.5f, MaxZ = 0.5f },
        ]);

        using var read = Read(document, catalogs);
        var boxes = Placed(read, null, null, default, 0, out _);
        Assert.Equal((0.5f, 2f, 0f), (boxes[0].half_extents.x, boxes[0].half_extents.z, boxes[0].yaw_degrees));
        Assert.Equal([0f, 0f, 0f, 1f], (float[])[.. (ReadOnlySpan<float>)boxes[0].orientation]);
        Assert.Equal([0u, 2u, 3u], boxes.Select(box => box.box_slot));
        Assert.Equal([2.25f, 2.25f, 0.5f], boxes.Select(box => box.bottom));
        Assert.All(boxes, box => Assert.Equal((9L, 0u, 3f, 1), (box.object_id, box.object_slot, box.top, box.found)));
        Placed(read, document, catalogs, default, 0, out _);
    }

    [NativeFact]
    public void BoxesFollowTheLivePlacementOfEverySlot()
    {
        var document = new TileWorldDocument { PlaneCount = 2, TileSize = 1.3f };
        using var mirror = document.StartNativeMirror();
        RegionCoord[] regions = [new(-1, -1), new(0, -1), default, new(2, 0)];
        foreach (var key in regions)
        {
            var plane = document.GetOrCreateRegion(key).Planes[0];
            for (int i = 0; i < TileRegion.TileCount; i++) plane.HeightsOrAlloc()[i] = (short)((i + key.Rx) * 7919 % 900 - 450);
        }

        (int SizeX, int SizeZ, float Offset, TileCollisionKind Kind, bool Roof)[] shapes =
        [
            (1, 1, 0f, TileCollisionKind.Solid, false), (3, 2, W0cOffset, TileCollisionKind.Diagonal, false),
            (2, 1, 45f, TileCollisionKind.Solid, false), (1, 2, 0f, TileCollisionKind.Solid, true),
            (1, 1, 0f, TileCollisionKind.Wall, false), (-1, 2, float.NaN, TileCollisionKind.Solid, false),
        ];
        float[] low = [-2.5f, -0.4f, 0f, 0.6f], high = [0.3f, 1.7f, 4f], base_ = [-1.5f, -0f, 0f, float.Epsilon, 0.5f];
        float[] yaws = [0f, 90f, 30f, -W0cOffset, 1e-6f, float.NaN, 180f];
        var catalogs = Load([.. Enumerable.Range('a', shapes.Length)]);
        for (int i = 0; i < shapes.Length; i++)
        {
            var archetype = catalogs.Archetypes[Id('a' + i)!];
            (archetype.SizeX, archetype.SizeZ, archetype.YawOffsetDegrees, archetype.CollisionKind, archetype.IsRoof) = shapes[i];
            archetype.CollisionBoxes = [];
            for (int slot = 0; slot < 35; slot++)
                archetype.CollisionBoxes.Add(slot % 9 == 8 ? null! : new()
                {
                    MinX = low[(slot + i) % 4], MaxX = high[slot % 3], MinY = base_[slot % 5], MaxY = 0.7f + slot % 2,
                    MinZ = low[slot * 3 % 4], MaxZ = high[(slot + i) / 2 % 3], YawDegrees = yaws[(slot * 2 + i) % 7],
                });
        }
        int[] turns = [0, 1, 2, 3, 5, -1, 372829, int.MinValue];
        for (int i = 0; i < 96; i++)
            document.GetRegion(regions[i % 4])!.Objects.Add(new()
            {
                Id = i % 20 - 10, ArchetypeId = Id('a' + i % 7)!, X = i * 13 % 260 - 66, Z = i * 11 % 120 - 60,
                Plane = i % 5 == 0 ? 1 : 0, Rotation = turns[i / 4 % turns.Length],
            });

        var seen = new HashSet<(bool Turned, int Plane, int Shape)>();
        using var read = Read(document, catalogs);
        foreach (var key in regions)
            for (int plane = 0; plane < 2; plane++)
            {
                var objects = document.GetRegion(key)!.Objects;
                foreach (var box in Placed(read, document, catalogs, key, plane, out _))
                    seen.Add((box.orientation[3] != 1f, plane, objects[(int)box.object_slot].ArchetypeId[0] - 'a'));
            }
        Assert.Equal([0, 1, 2], seen.Select(box => box.Shape).Distinct().Order());
        Assert.Equal(4, seen.Select(box => (box.Turned, box.Plane)).Distinct().Count());
    }

    [NativeFact]
    public void SuppliedBoxesFollowTheLiveOnesToTheFloatLimits()
    {
        const float most = float.MaxValue, endless = float.PositiveInfinity;
        float below = MathF.BitDecrement(most);
        var document = new TileWorldDocument { PlaneCount = 1 };
        using var mirror = document.StartNativeMirror();
        Array.Fill(document.GetOrCreateRegion(default).Planes[0].HeightsOrAlloc(), (short)100);
        // The last corner is missing, so a plan that covers the whole region fails.
        document.GetOrCreateRegion(new(1, 0)).Planes[0].Heights = new short[TileRegion.TileCount - 1];
        (float Min, float Max)[] spans =
        [
            (-0.5f, 0.5f), (0f, float.Epsilon), (0f, 3 * float.Epsilon), (-below, below), (-most, most), (3e38f, 3.4e38f), (-3.35e38f, 3.35e38f),
            (-1e38f, 1e38f), (-2.5e38f, 2.5e38f), (-most, below), (0f, endless), (-endless, endless), (float.NaN, 1f), (1f, 1f), (1e9f, 1.0000001e9f),
        ];
        (float Min, float Max)[] heights =
        [
            (0.5f, 1f), (0.5f, 0.50000006f), (-1f, 1f), (-most, most), (1e38f, 3.4e38f), (-endless, 1f), (0.5f, endless), (-0f, float.Epsilon),
        ];
        (int Rotation, float Offset, float Yaw)[] turns =
        [
            (0, 0f, 0f), (1, 0f, 0f), (0, 0f, 90f), (0, W0cOffset, 0f), (0, 0f, 45f), (2, 1e-6f, 0f), (0, 0f, float.Epsilon), (372828, 0f, 90f),
            (1, 3e-6f, 16.738016f), (0, 3e38f, 3e38f), (0, 0f, endless), (0, float.NaN, 0f), (0, endless, 0f), (0, 45f, -45f),
        ];
        var seen = new HashSet<(bool Found, bool Failed, bool Turned)>();
        using var read = Read(document, null);
        for (int turn = 0; turn < turns.Length; turn++)
            for (int i = 0; i < spans.Length * heights.Length; i++)
            {
                var (rotation, offset, yaw) = turns[turn];
                (var x, var y, var z) = (spans[i % spans.Length], heights[i / spans.Length], spans[(i + turn) * 7 % spans.Length]);
                var box = Place(read, document, null, Supplied(new() { SizeX = 1 + i % 2, SizeZ = 1, YawOffsetDegrees = offset },
                    new() { X = 10, Z = 20, Rotation = rotation },
                    new() { MinX = x.Min, MaxX = x.Max, MinY = y.Min, MaxY = y.Max, MinZ = z.Min, MaxZ = z.Max, YawDegrees = yaw }), out var outcome);
                seen.Add((box.found != 0, outcome.kind != 0, box.orientation[1] != 0f));
            }
        Assert.Equal([(false, false, false), (false, true, false), (true, false, false), (true, false, true)], seen.Order());
    }

    [NativeFact]
    public void HeldBoxesKeepTheirSlotsThroughEdits()
    {
        var document = Complete();
        var catalogs = Catalogs();
        using var mirror = document.StartNativeMirror();
        var objects = document.GetRegion(default)!.Objects;
        objects[0].Rotation = 0;
        var oak = catalogs.Archetypes["oak"];
        TileCollisionBox trunk = new() { MinX = -0.25f, MaxX = 0.25f, MinY = 0.5f, MaxY = 2f, MinZ = -0.5f, MaxZ = 0.5f };
        oak.CollisionBoxes = [trunk, null!, new() { MaxX = 1f, MaxY = 1f, MaxZ = 1f }];

        using var held = Read(document, catalogs);
        var before = Placed(held, document, catalogs, default, 0, out _);
        Assert.Equal([0u, 2u], before.Select(box => box.box_slot));
        Assert.Equal(Bytes(before[1]), Bytes(Place(held, document, catalogs, Attached(default, 0, 2), out _)));
        Assert.Equal(Bytes(default), Bytes(Place(held, document, catalogs, Attached(default, 0, 1), out _)));

        (trunk.YawDegrees, oak.CollisionBoxes[2].MaxX) = (30f, -1f);
        objects[0].Id = long.MinValue;
        objects.AddRange([null!, new() { ArchetypeId = "oak", Plane = 2 }]);
        oak.IsRoof = true;
        using var edited = Read(document, catalogs);
        // A roof keeps its boxes for a caller that names one.
        var after = Place(edited, document, catalogs, Attached(default, 0, 0), out _);
        Assert.Equal((long.MinValue, 30f), (after.object_id, after.yaw_degrees));
        Assert.Equal(Bytes(default), Bytes(Place(edited, document, catalogs, Attached(default, 0, 2), out _)));
        Assert.Equal(Bytes(default), Bytes(Place(edited, document, catalogs, Attached(new(0, 1), 0, 0), out _)));
        Assert.Equal(before.Select(Bytes), Placed(held, null, null, default, 0, out _).Select(Bytes));
        Assert.Equal(Bytes(before[0]), Bytes(Place(held, null, null, Attached(default, 0, 0), out _)));

        Assert.Empty(Placed(edited, document, catalogs, default, 0, out var outcome));
        Assert.Equal((KHAOZ_TILES_OUTCOME_NULL_REFERENCE, 1u), (TileProductOutcome.Read(outcome).Kind, TileProductOutcome.Read(outcome).Index));
        Fails(edited, 1, 0, new(KHAOZ_TILES_OUTCOME_NULL_REFERENCE, KHAOZ_TILES_PARAMETER_NONE, KHAOZ_TILES_OUTCOME_FIELD_OBJECTS)
        { Region = default(RegionCoord), Index = 1 }, document);
        Fails(edited, 2, 0, new(KHAOZ_TILES_OUTCOME_ARGUMENT_OUT_OF_RANGE, KHAOZ_TILES_PARAMETER_PLANE, KHAOZ_TILES_OUTCOME_FIELD_NONE)
        { Plane = 2 }, document);
        // No live read takes a slot, so nothing shows how it fails past the end.
        foreach (uint slot in (uint[])[3, 1u << 31, uint.MaxValue])
        {
            Fails(edited, slot, 0, new(KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE, KHAOZ_TILES_PARAMETER_NONE, KHAOZ_TILES_OUTCOME_FIELD_OBJECTS)
            { Region = default(RegionCoord), Index = slot }, null);
            Fails(edited, 0, slot, new(KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE, KHAOZ_TILES_PARAMETER_NONE, KHAOZ_TILES_OUTCOME_FIELD_COLLISION_BOXES)
            { Region = default(RegionCoord), Index = slot }, null);
        }

        using var bare = Read(document, null);
        Assert.Equal(1, Place(bare, document, null, Supplied(new(), new() { X = 3, Z = 4 }, trunk), out _).found);
        Assert.Equal(KHAOZ_TILES_CATALOG_UNAVAILABLE,
            Refused<TileAdmissionException>(bare, read => Placed(read, null, null, default, 0, out _)).Reason);

        void Fails(in TileNativeRead read, uint objectSlot, uint boxSlot, TileProductOutcome expected, TileWorldDocument? live)
        {
            Assert.Equal(Bytes(default), Bytes(Place(read, live, catalogs, Attached(default, objectSlot, boxSlot), out var failure)));
            Assert.Equal(expected, TileProductOutcome.Read(failure));
        }
    }

    internal static TileRowFrame Replay(TileCommand command)
    {
        Assert.Equal(BoxesOracle.PlaceOperation, command.Word(0));
        int queries = 1;
        var scenes = BoxesOracle.Scenes(command, ref queries);
        var catalogs = new TileWorldCatalogs();
        return TileWorldReplay.Run(command, scenes, Apply, Answer, () => catalogs);

        void Apply(TileWorldDocument document, BoxesOracle.Scene scene)
        {
            catalogs = TilePlacementParityTests.Apply(document, scene.Placed, catalogs);
            SetShapes(catalogs, scene.Placed.Archetypes, scene.Shapes);
        }

        List<TileRow> Answer(in TileNativeRead read, TileWorldDocument? live)
        {
            var rows = new List<TileRow>();
            for (int at = queries; at < command.Payload.Length / sizeof(uint);)
            {
                var query = BoxesOracle.ReadQuery(command, ref at);
                var region = new RegionCoord(query.Region.Rx, query.Region.Rz);
                List<TileRow> answer;
                khaoz_tiles_product_outcome outcome;
                if (query.Mode == BoxesOracle.RegionQuery)
                {
                    var boxes = Placed(read, live, catalogs, region, query.Plane, out outcome);
                    answer = [new(1, TileFieldType.U32, (uint)boxes.Length), .. boxes.SelectMany(box => Fields(box, true))];
                }
                else
                {
                    bool attached = query.Mode == BoxesOracle.AttachedQuery;
                    var box = Place(read, live, catalogs,
                        attached ? Attached(region, (uint)query.ObjectSlot, (uint)query.BoxSlot) : Supplied(query), out outcome);
                    answer = [new(2, TileFieldType.Bool, box.found), .. Fields(box, attached)];
                }
                rows.AddRange(TileProductOutcome.Read(outcome).ToException() is { } error ? TileOutcomeRows.Failure(error) : answer);
            }
            return rows;
        }

        static khaoz_tiles_box_request Supplied(BoxesOracle.Query query)
        {
            var (archetype, placed) = (query.Archetype, query.Object);
            return TileBoxParityTests.Supplied(new() { SizeX = archetype.SizeX, SizeZ = archetype.SizeZ, YawOffsetDegrees = archetype.YawOffset },
                new() { X = placed.X, Z = placed.Z, Plane = placed.Plane, Rotation = placed.Rotation }, Live(query.Box));
        }
    }

    /// <summary>Writes the collision kind and the box list of each archetype into live catalogs that list it.</summary>
    internal static void SetShapes(TileWorldCatalogs catalogs, PlacementOracle.Archetype[] archetypes, BoxesOracle.Shape[] shapes)
    {
        foreach (var (archetype, shape) in archetypes.Zip(shapes))
        {
            var live = catalogs.Archetypes[Id(archetype.Key)!];
            (live.CollisionKind, live.CollisionBoxes) = ((TileCollisionKind)shape.Kind, shape.Boxes?.Select(Live).ToList());
        }
    }

    private static TileCollisionBox Live(BoxesOracle.Box box) => !box.Filled ? null! : new()
    {
        MinX = box.MinX, MaxX = box.MaxX, MinY = box.MinY, MaxY = box.MaxY, MinZ = box.MinZ, MaxZ = box.MaxZ, YawDegrees = box.Yaw,
    };

    internal static List<TileRow> Fields(khaoz_tiles_placed_box box, bool attached)
    {
        bool found = box.found != 0, sourced = found && attached;
        List<TileRow> rows =
        [
            Whole(3, box.region.rx), Whole(4, box.region.rz), Whole(5, box.plane), new(6, TileFieldType.U32, box.object_slot, Present: sourced),
            new(7, TileFieldType.U32, box.box_slot, Present: sourced), new(8, TileFieldType.I64, (ulong)box.object_id, Present: sourced),
        ];
        ReadOnlySpan<float> orientation = box.orientation;
        ReadOnlySpan<float> values =
        [
            box.centre.x, box.centre.y, box.centre.z, box.half_extents.x, box.half_extents.y, box.half_extents.z, box.bottom, box.top,
            box.yaw_degrees, .. orientation,
        ];
        foreach (float value in values) rows.Add(TileRow.Float((uint)rows.Count + 3, value) with { Present = found });
        return rows;

        TileRow Whole(uint id, int value) => new(id, TileFieldType.I32, (uint)value, Present: sourced);
    }

    /// <summary>The native box, compared with the live placement unless there is no document.</summary>
    internal static khaoz_tiles_placed_box Place(in TileNativeRead read, TileWorldDocument? live, TileWorldCatalogs? catalogs,
        khaoz_tiles_box_request asked, out khaoz_tiles_product_outcome outcome)
    {
        ulong lease = read.ProductLease(out var context);
        var request = asked;
        khaoz_tiles_placed_box box;
        khaoz_tiles_product_outcome failure;
        khaoz_tiles_refusal refusal;
        int status = khaoz_tiles_place_box(lease, &context, &request, &box, &failure, &refusal);
        TileNativeRefusal.ThrowIfFailed(status, refusal);
        outcome = failure;
        var answer = box;
        if (live is not null) TileCellsParityTests.AssertLive(() => Assert.Equal(Bytes(LiveBox(live, catalogs, asked)), Bytes(answer)), failure);
        return answer;
    }

    /// <summary>Sizes and fills on one lease, and compares with the live loops unless there is no document.</summary>
    internal static khaoz_tiles_placed_box[] Placed(in TileNativeRead read, TileWorldDocument? live, TileWorldCatalogs? catalogs, RegionCoord region,
        int plane, out khaoz_tiles_product_outcome outcome)
    {
        ulong lease = read.ProductLease(out var context);
        int status = Fill(lease, context, region, plane, [], out var sizes, out _, out var refusal);
        if (status != (int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY) TileNativeRefusal.ThrowIfFailed(status, refusal);
        var boxes = new khaoz_tiles_placed_box[sizes.boxes_required];
        status = Fill(lease, context, region, plane, boxes, out var counts, out var failure, out refusal);
        TileNativeRefusal.ThrowIfFailed(status, refusal);
        Assert.Equal(boxes.Length, (int)counts.boxes_written);
        outcome = failure;
        if (live is not null)
            TileCellsParityTests.AssertLive(() => Assert.Equal(LiveBoxes(live, catalogs!, region, plane).Select(Bytes), boxes.Select(Bytes)), failure);
        return boxes;
    }

    private static int Fill(ulong lease, khaoz_tiles_read_context context, RegionCoord region, int plane, khaoz_tiles_placed_box[] boxes,
        out khaoz_tiles_box_counts counts, out khaoz_tiles_product_outcome outcome, out khaoz_tiles_refusal refusal)
    {
        fixed (khaoz_tiles_placed_box* rows = boxes)
        fixed (khaoz_tiles_box_counts* sizes = &counts)
        fixed (khaoz_tiles_product_outcome* failure = &outcome)
        fixed (khaoz_tiles_refusal* denial = &refusal)
        {
            var buffers = new khaoz_tiles_box_buffers { boxes = rows, box_capacity = (uint)boxes.Length };
            return khaoz_tiles_read_placed_boxes(lease, &context, new() { rx = region.Rx, rz = region.Rz }, plane, &buffers, sizes, failure, denial);
        }
    }

    private static khaoz_tiles_placed_box LiveBox(TileWorldDocument live, TileWorldCatalogs? catalogs, khaoz_tiles_box_request asked)
    {
        var corners = TileLoadedCorners.Of(live);
        if ((khaoz_tiles_placement_mode)asked.mode == KHAOZ_TILES_PLACEMENT_SUPPLIED)
        {
            var tile = asked.anchor_tile;
            var box = asked.box;
            var supplied = new TileObject { X = tile.x, Z = tile.z, Plane = tile.plane, Rotation = asked.rotation };
            var values = new TileCollisionBox
            {
                MinX = box.min_x, MaxX = box.max_x, MinY = box.min_y, MaxY = box.max_y, MinZ = box.min_z, MaxZ = box.max_z, YawDegrees = box.yaw_degrees,
            };
            return TileCollisionBoxes.TryPlace(live, corners, new() { SizeX = asked.size_x, SizeZ = asked.size_z, YawOffsetDegrees = asked.yaw_offset_degrees },
                supplied, values, out var alone) ? Record(alone) : default;
        }
        var key = new RegionCoord(asked.region.rx, asked.region.rz);
        if (live.GetRegion(key) is not { } region) return default;
        var placed = region.Objects[(int)asked.object_slot];
        if (catalogs!.Archetype(placed.ArchetypeId) is not { } archetype) return default;
        return TileCollisionBoxes.TryPlace(live, corners, archetype, placed, archetype.CollisionBoxes![(int)asked.box_slot], out var found)
            ? Record(found, key, placed, (int)asked.object_slot, (int)asked.box_slot) : default;
    }

    /// <summary>The object and box loops of the physics builder over one region and plane, with the slots it drops.</summary>
    private static List<khaoz_tiles_placed_box> LiveBoxes(TileWorldDocument live, TileWorldCatalogs catalogs, RegionCoord key, int plane)
    {
        var boxes = new List<khaoz_tiles_placed_box>();
        if (live.GetRegion(key) is not { } region) return boxes;
        var corners = TileLoadedCorners.Of(live);
        for (int slot = 0; slot < region.Objects.Count; slot++)
        {
            var placed = region.Objects[slot];
            if (placed.Plane != plane || catalogs.Archetype(placed.ArchetypeId) is not { } archetype || !TileCollisionBoxes.Describes(archetype)) continue;
            for (int i = 0; i < archetype.CollisionBoxes!.Count; i++)
                if (TileCollisionBoxes.TryPlace(live, corners, archetype, placed, archetype.CollisionBoxes[i], out var found))
                    boxes.Add(Record(found, key, placed, slot, i));
        }
        return boxes;
    }

    private static khaoz_tiles_placed_box Record(TilePlacedCollisionBox found, RegionCoord key, TileObject placed, int objectSlot, int boxSlot) =>
        Record(found) with
        {
            object_id = placed.Id, region = new() { rx = key.Rx, rz = key.Rz }, plane = placed.Plane, object_slot = (uint)objectSlot, box_slot = (uint)boxSlot,
        };

    private static khaoz_tiles_placed_box Record(TilePlacedCollisionBox found)
    {
        var record = new khaoz_tiles_placed_box
        {
            centre = new() { x = found.Centre.X, y = found.Centre.Y, z = found.Centre.Z },
            half_extents = new() { x = found.HalfExtents.X, y = found.HalfExtents.Y, z = found.HalfExtents.Z },
            bottom = found.Bottom, top = found.Top, yaw_degrees = found.YawDegrees, found = 1,
        };
        var turn = found.Orientation;
        (record.orientation[0], record.orientation[1], record.orientation[2], record.orientation[3]) = (turn.X, turn.Y, turn.Z, turn.W);
        return record;
    }

    private static khaoz_tiles_box_request Supplied(TileObjectArchetype archetype, TileObject placed, TileCollisionBox box) =>
        Request(KHAOZ_TILES_PLACEMENT_SUPPLIED) with
        {
            anchor_tile = new() { x = placed.X, z = placed.Z, plane = placed.Plane }, size_x = archetype.SizeX, size_z = archetype.SizeZ,
            rotation = placed.Rotation, yaw_offset_degrees = archetype.YawOffsetDegrees,
            box = new()
            {
                min_x = box.MinX, max_x = box.MaxX, min_y = box.MinY, max_y = box.MaxY, min_z = box.MinZ, max_z = box.MaxZ, yaw_degrees = box.YawDegrees,
            },
        };

    internal static khaoz_tiles_box_request Attached(RegionCoord region, uint objectSlot, uint boxSlot) =>
        Request(KHAOZ_TILES_PLACEMENT_ATTACHED) with { region = new() { rx = region.Rx, rz = region.Rz }, object_slot = objectSlot, box_slot = boxSlot };

    private static khaoz_tiles_box_request Request(khaoz_tiles_placement_mode mode) =>
        new() { byte_size = (uint)sizeof(khaoz_tiles_box_request), abi_version = KHAOZ_NATIVE_ABI_VERSION, mode = (byte)mode };

    private static byte[] Bytes(khaoz_tiles_placed_box box) => MemoryMarshal.AsBytes(new ReadOnlySpan<khaoz_tiles_placed_box>(in box)).ToArray();
}
