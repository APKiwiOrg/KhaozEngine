using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Tests.WorldData.TileProductFixture;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Compares the native ground cell and lattice position reads with the live document, and replays the cell steps.</summary>
public sealed unsafe class TileCellsParityTests
{
    internal readonly record struct Query(TileCoord Tile, bool IncludeNoDraw = false, byte Point = 0, int OriginX = 0, int OriginZ = 0);

    [NativeFact]
    public void AnAbortedQuestionCannotReplaceThePublishedWorld()
    {
        var world = new TileWorldDocument();
        using var lifetime = TileVersionReads.Open(world);
        world.GetOrCreateRegion(default);
        world.SetUnderlay(0, 0, 0, 3);
        var native = TileNativeWorld.Of(world);
        var shown = native.Publish();
        var tile = new Query(new(0, 0, 0));
        using (TileWorldStep.Begin(world))
        {
            world.SetUnderlay(0, 0, 0, 7);
            using var within = native.Ask().Hold();
            Assert.Equal((ushort)7, Cell(within, null, tile, out _, out _).underlay);
            var refusal = Assert.Throws<TileWorldException>(() => native.Publish());
            Assert.Equal(TileWorldRefusal.StepRunning, refusal.Reason);
        }
        using var restored = native.Ask().Hold();
        Assert.Equal((ushort)3, Cell(restored, null, tile, out _, out _).underlay);
        Assert.Same(shown, native.Shown);
    }

    [NativeFact]
    public void MissingOverlayKeepsAuthoredDiagonal()
    {
        const int half = 10 * TileRegion.Size + 10, full = half + 10;
        var document = new TileWorldDocument();
        using var lifetime = TileVersionReads.Open(document);
        var plane = document.GetOrCreateRegion(default).Planes[0];
        plane.UnderlayOrAlloc().Fill((ushort)9);
        foreach (int at in (int[])[half, full])
        {
            plane.HeightsOrAlloc()[at + 1] = 30;
            plane.HeightsOrAlloc()[at + TileRegion.Size] = -30;
            plane.HeightsOrAlloc()[at + TileRegion.Size + 1] = 60;
            plane.OverlayRotationOrAlloc()[at] = 253;
        }
        plane.OverlayShapeOrAlloc()[half] = (byte)TileOverlayShape.DiagonalHalf;

        using var read = Read(document, null);
        var cell = Cell(read, document, new(new(10, 10, 0)), out var triangles, out _);
        Assert.Equal(253, document.GetOverlayRotation(10, 10, 0));
        Assert.Equal(253, cell.raw_rotation);
        Assert.Equal((byte)TileOverlayShape.DiagonalHalf, cell.authored_shape);
        Assert.Equal((byte)TileOverlayShape.Full, cell.effective_cut);
        Assert.Equal(0, cell.split_sw_ne);
        Assert.Equal([new TileLatticeTriangle(TileLatticePoint.Sw, TileLatticePoint.Se, TileLatticePoint.Nw, true),
            new TileLatticeTriangle(TileLatticePoint.Se, TileLatticePoint.Ne, TileLatticePoint.Nw, true)], triangles);

        var control = Cell(read, document, new(new(20, 10, 0)), out triangles, out _);
        Assert.Equal(1, control.drawable);
        Assert.Equal(1, control.split_sw_ne);
        Assert.Equal(new TileLatticeTriangle(TileLatticePoint.Sw, TileLatticePoint.Se, TileLatticePoint.Ne, true), triangles[0]);
    }

    [NativeFact]
    public void ANoDrawTileIsDescribedOnlyWhenAsked()
    {
        var document = new TileWorldDocument();
        using var lifetime = TileVersionReads.Open(document);
        document.GetOrCreateRegion(default);
        foreach (int x in (int[])[3, 7])
        {
            document.SetOverlay(x, 5, 0, 65000);
            document.SetOverlayShape(x, 5, 0, TileOverlayShape.CornerQuarter);
            document.SetSettings(x, 5, 0, TileSettings.NoDraw);
        }
        document.SetUnderlay(3, 5, 0, 1);
        document.SetCornerHeightCm(4, 6, 0, 100);

        using var read = Read(document, null);
        Assert.Equal(0, Cell(read, document, new(new(3, 5, 0)), out var triangles, out _).drawable);
        Assert.Empty(triangles);

        var hidden = Cell(read, document, new(new(3, 5, 0), IncludeNoDraw: true), out triangles, out _);
        Assert.Equal((1, (byte)TileOverlayShape.CornerQuarter, 0, 0), (hidden.drawable, hidden.effective_cut, hidden.raw_rotation, hidden.split_sw_ne));
        Assert.Equal(4, triangles.Length);
        Assert.Equal(new TileLatticeTriangle(TileLatticePoint.Sw, TileLatticePoint.MidS, TileLatticePoint.MidW, true), triangles[0]);

        // Without an underlay there is no ground to describe either way.
        Assert.Equal(0, Cell(read, document, new(new(7, 5, 0), IncludeNoDraw: true), out triangles, out _).drawable);
        Assert.Empty(triangles);
    }

    [NativeFact]
    public void EveryShapeTurnAndSettingByteMatchesTheLiveCell()
    {
        var document = new TileWorldDocument { PlaneCount = 2, TileSize = 1.3f };
        using var lifetime = TileVersionReads.Open(document);
        var plane = document.GetOrCreateRegion(default).Planes[0];
        for (int i = 0; i < TileRegion.TileCount; i++)
        {
            plane.HeightsOrAlloc()[i] = (short)(i * 7919 % 65536 - 32768);
            plane.UnderlayOrAlloc()[i] = (ushort)(i % 11);
            plane.OverlayOrAlloc()[i] = (ushort)(i % 3);
            plane.OverlayShapeOrAlloc()[i] = (byte)(i % 2 == 0 ? i / 2 % 4 : i);
            plane.OverlayRotationOrAlloc()[i] = (byte)(i / 8);
            plane.SettingsOrAlloc()[i] = (byte)(i * 5);
        }

        using var read = Read(document, null);
        for (int i = 0; i < TileRegion.TileCount; i++)
        {
            var tile = new TileCoord(i % TileRegion.Size, i / TileRegion.Size, 0);
            Drawable(read, document, new(tile), out _);
            Cell(read, document, new(tile), out _, out _);
            Cell(read, document, new(tile, IncludeNoDraw: true), out _, out _);
            Position(read, document, new(tile, Point: (byte)(i % 10), OriginX: i * 524287, OriginZ: -i), out _);
        }
        Cell(read, document, new(new(5, 5, 1)), out _, out _);
        Position(read, document, new(new(int.MaxValue, int.MaxValue, 1), Point: byte.MaxValue, OriginX: int.MinValue), out _);
    }

    internal static TileRowFrame Replay(TileCommand command)
    {
        int queries = 1;
        var worlds = CellsOracle.Worlds(command, ref queries);
        return TileWorldReplay.Run(command, worlds, Apply, (in read, live) => Answer(read, command, queries, live));
    }

    private static List<TileRow[]> Answer(in TileVersionHold read, TileCommand command, int at, TileWorldDocument? live)
    {
        var rows = new List<TileRow[]>();
        while (at < command.Payload.Length / sizeof(uint))
        {
            khaoz_tiles_product_outcome outcome;
            TileRow[] product;
            switch (command.Word(0))
            {
                case CellsOracle.DrawableOperation:
                    product = [Flag(1, Drawable(read, live, new(Tile(ref at)), out outcome))];
                    break;
                case CellsOracle.DescribeOperation:
                    bool include = Next(ref at) != 0;
                    product = CellRows(Cell(read, live, new(Tile(ref at), include), out var triangles, out outcome), triangles);
                    break;
                case CellsOracle.PositionOperation:
                    byte point = checked((byte)Next(ref at));
                    var position = Position(read, live, new(Tile(ref at), Point: point, OriginX: Next(ref at), OriginZ: Next(ref at)), out outcome);
                    product = [TileRow.Float(1, position.X), TileRow.Float(2, position.Y), TileRow.Float(3, position.Z)];
                    break;
                default:
                    throw new InvalidDataException($"Unknown cell operation {command.Word(0)}.");
            }
            rows.Add(TileProductOutcome.Read(outcome).ToException() is { } error ? TileOutcomeRows.Failure(error) : product);
        }
        return rows;

        int Next(ref int next) => LatticeOracle.Next(command, ref next);
        TileCoord Tile(ref int next) => new(Next(ref next), Next(ref next), Next(ref next));
    }

    internal static TileRow[] CellRows(khaoz_tiles_cell_desc cell, TileLatticeTriangle[] triangles) =>
    [
        Flag(1, cell.drawable != 0), new(2, TileFieldType.U16, cell.underlay), new(3, TileFieldType.U8, cell.settings),
        new(4, TileFieldType.U8, cell.authored_shape), new(5, TileFieldType.U8, cell.raw_rotation),
        new(6, TileFieldType.U16, cell.overlay), new(7, TileFieldType.U8, cell.effective_cut),
        Flag(8, cell.split_sw_ne != 0), new(9, TileFieldType.U32, cell.triangle_count),
        .. triangles.SelectMany(triangle => (TileRow[])
        [
            new(10, TileFieldType.U8, (ulong)triangle.A), new(11, TileFieldType.U8, (ulong)triangle.B),
            new(12, TileFieldType.U8, (ulong)triangle.C), Flag(13, triangle.Overlay),
        ]),
    ];

    private static TileRow Flag(uint id, bool value) => new(id, TileFieldType.Bool, value ? 1u : 0u);

    internal static bool Drawable(in TileVersionHold read, TileWorldDocument? live, Query query, out khaoz_tiles_product_outcome outcome)
    {
        ulong lease = read.ProductLease(out var context);
        byte drawable;
        khaoz_tiles_product_outcome failure;
        khaoz_tiles_refusal refusal;
        int status = khaoz_tiles_is_drawable(lease, &context, Coord(query.Tile), &drawable, &failure, &refusal);
        TileNativeRefusal.ThrowIfFailed(status, refusal);
        outcome = failure;
        bool draws = drawable != 0;
        if (live is not null)
            AssertLive(() => Assert.Equal(TileGroundTriangles.IsDrawable(live, query.Tile.X, query.Tile.Z, query.Tile.Plane), draws), failure);
        return draws;
    }

    internal static khaoz_tiles_cell_desc Cell(in TileVersionHold read, TileWorldDocument? live, Query query,
        out TileLatticeTriangle[] triangles, out khaoz_tiles_product_outcome outcome)
    {
        ulong lease = read.ProductLease(out var context);
        var request = new khaoz_tiles_cell_request
        {
            byte_size = (uint)sizeof(khaoz_tiles_cell_request), abi_version = KHAOZ_NATIVE_ABI_VERSION,
            tile = Coord(query.Tile), include_no_draw = (byte)(query.IncludeNoDraw ? 1 : 0),
        };
        var rows = stackalloc khaoz_tiles_lattice_triangle[TileTriangulation.MaxTriangles];
        var buffers = new khaoz_tiles_triangle_buffers { triangles = rows, triangle_capacity = TileTriangulation.MaxTriangles };
        khaoz_tiles_triangle_counts counts;
        khaoz_tiles_cell_desc cell;
        khaoz_tiles_product_outcome failure;
        khaoz_tiles_refusal refusal;
        int status = khaoz_tiles_describe_cell(lease, &context, &request, &cell, &buffers, &counts, &failure, &refusal);
        TileNativeRefusal.ThrowIfFailed(status, refusal);
        outcome = failure;
        Assert.Equal(cell.triangle_count, counts.triangles_written);
        var written = new TileLatticeTriangle[counts.triangles_written];
        for (int i = 0; i < written.Length; i++)
            written[i] = new((TileLatticePoint)rows[i].a, (TileLatticePoint)rows[i].b, (TileLatticePoint)rows[i].c, rows[i].overlay != 0);
        triangles = written;
        var answer = cell;
        if (live is not null) AssertLive(() => LiveCell(live, query, answer, written), failure);
        return answer;
    }

    private static void LiveCell(TileWorldDocument live, Query query, khaoz_tiles_cell_desc cell, TileLatticeTriangle[] triangles)
    {
        (int x, int z, int plane) = query.Tile;
        var expected = new TileLatticeTriangle[TileTriangulation.MaxTriangles];
        bool described = TileGroundTriangles.TryDescribe(live, x, z, plane, out var cut, expected);
        // The live question has no such option, so a tile that only this query describes is cut from its own corners.
        if (!described && query.IncludeNoDraw && live.GetUnderlay(x, z, plane) != 0)
        {
            described = true;
            cut = TileGroundTriangles.Describe(live, x, z, plane, live.CornerHeightCm(x, z, plane), live.CornerHeightCm(x + 1, z, plane),
                live.CornerHeightCm(x, z + 1, plane), live.CornerHeightCm(x + 1, z + 1, plane), out _, expected);
        }
        Assert.Equal(described, cell.drawable != 0);
        Assert.Equal(cut, new TileGroundCell((TileOverlayShape)cell.effective_cut, cell.raw_rotation, cell.split_sw_ne != 0, (int)cell.triangle_count));
        Assert.Equal(expected[..cut.TriangleCount], triangles);
        Assert.Equal(live.GetUnderlay(x, z, plane), cell.underlay);
        Assert.Equal(cell.underlay == 0 || query.IncludeNoDraw ? TileSettings.None : live.GetSettings(x, z, plane), (TileSettings)cell.settings);
        Assert.Equal(described ? live.GetOverlayShape(x, z, plane) : default, (TileOverlayShape)cell.authored_shape);
        Assert.Equal(described ? live.GetOverlay(x, z, plane) : 0, cell.overlay);
    }

    internal static Vector3 Position(in TileVersionHold read, TileWorldDocument? live, Query query, out khaoz_tiles_product_outcome outcome)
    {
        ulong lease = read.ProductLease(out var context);
        var request = new khaoz_tiles_lattice_request
        {
            byte_size = (uint)sizeof(khaoz_tiles_lattice_request), abi_version = KHAOZ_NATIVE_ABI_VERSION,
            tile = Coord(query.Tile), origin_x = query.OriginX, origin_z = query.OriginZ, point = query.Point,
        };
        khaoz_tiles_vec3 at;
        khaoz_tiles_product_outcome failure;
        khaoz_tiles_refusal refusal;
        int status = khaoz_tiles_lattice_position(lease, &context, &request, &at, &failure, &refusal);
        TileNativeRefusal.ThrowIfFailed(status, refusal);
        outcome = failure;
        var position = new Vector3(at.x, at.y, at.z);
        if (live is not null)
            AssertLive(() => Assert.Equal(Bits(TileGroundTriangles.LatticePosition(live, query.Tile.X, query.Tile.Z, query.Tile.Plane,
                (TileLatticePoint)query.Point, query.OriginX, query.OriginZ)), Bits(position)), failure);
        return position;
    }

    internal static void AssertLive(Action compare, khaoz_tiles_product_outcome failure)
    {
        if (failure.kind != 0) AssertSameFailure(compare, failure);
        else compare();
    }

    internal static uint[] Bits(Vector3 value) =>
        [BitConverter.SingleToUInt32Bits(value.X), BitConverter.SingleToUInt32Bits(value.Y), BitConverter.SingleToUInt32Bits(value.Z)];

    private static khaoz_tiles_tile_coord Coord(TileCoord tile) => new() { x = tile.X, z = tile.Z, plane = tile.Plane };

    internal static void Apply(TileWorldDocument document, CellsOracle.Cells world)
    {
        TileWorldReplay.PrepareRegions(document, world.Heights.PlaneCount, world.Heights.Regions.Select(region => Key(region.Coord)));
        foreach (var (region, ground) in world.Heights.Regions.Zip(world.Planes))
        {
            var planes = document.GetOrCreateRegion(Key(region.Coord)).Planes;
            for (int i = 0; i < planes.Length; i++)
            {
                if (i >= ground.Length)
                {
                    planes[i] = new();
                    continue;
                }
                planes[i].Heights = TileUnbuildableSteps.Layer(region.Planes[i].Heights);
                planes[i].Underlay = Layer(ground[i].Underlay, value => (ushort)value);
                planes[i].Overlay = Layer(ground[i].Overlay, value => (ushort)value);
                planes[i].OverlayShape = Layer(ground[i].Shape, value => (byte)value);
                planes[i].OverlayRotation = Layer(ground[i].Rotation, value => (byte)value);
                planes[i].Settings = Layer(ground[i].Settings, value => (byte)value);
            }
        }
        document.PlaneHeight = world.Heights.PlaneHeight;
        document.TileSize = world.Heights.TileSize;

        static TileLayer<T>? Layer<T>(int[]? values, Converter<int, T> narrow) where T : unmanaged, IEquatable<T> =>
            TileUnbuildableSteps.Layer(values is null ? null : Array.ConvertAll(values, narrow));
        static RegionCoord Key(LatticeOracle.Key key) => new(key.Rx, key.Rz);
    }
}
