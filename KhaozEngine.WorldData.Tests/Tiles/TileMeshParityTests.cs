using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Tests.WorldData.TileProductFixture;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Compares the native ground mesh of a region with the live build, and replays the mesh steps.</summary>
public sealed unsafe class TileMeshParityTests
{
    internal readonly record struct Mesh(Vector3[] Positions, int[] Indices);

    [NativeFact]
    public void MeshKeepsOrderedRegionLocalVertices()
    {
        var far = RegionCoord.Of(int.MaxValue, int.MinValue);
        var document = new TileWorldDocument { TileSize = 1.3f };
        using var lifetime = TileVersionReads.Open(document);
        foreach (var key in (RegionCoord[])[default, far])
        {
            var plane = document.GetOrCreateRegion(key).Planes[0];
            for (int i = 0; i < TileRegion.TileCount; i++) plane.HeightsOrAlloc()[i] = (short)(i * 37 % 991 - 400);
            foreach (int tile in (int[])[0, 9, 2 * TileRegion.Size + 3, TileRegion.TileCount - 1]) plane.UnderlayOrAlloc()[tile] = 9;
            plane.OverlayOrAlloc()[9] = 6;
            plane.OverlayShapeOrAlloc()[9] = (byte)TileOverlayShape.CornerQuarter;
        }

        using var read = Read(document, null);
        var control = Build(read, document, default, 0, out _);
        var distant = Build(read, document, far, 0, out _);
        Assert.Equal(3 * (2 + 4 + 2 + 2), control.Positions.Length);
        Assert.Equal(control.Positions.SelectMany(TileCellsParityTests.Bits), distant.Positions.SelectMany(TileCellsParityTests.Bits));
        Assert.Equal(Enumerable.Range(0, distant.Positions.Length), distant.Indices);
    }

    [NativeFact]
    public void WholeRegionMeshMatchesTheLiveBuildAcrossItsSeams()
    {
        var document = new TileWorldDocument { PlaneCount = 2, TileSize = 1.3f };
        using var lifetime = TileVersionReads.Open(document);
        foreach (var key in (RegionCoord[])[new(-3, 2), new(-2, 2), new(-3, 3)])
        {
            var plane = document.GetOrCreateRegion(key).Planes[0];
            for (int i = 0; i < TileRegion.TileCount; i++)
            {
                plane.HeightsOrAlloc()[i] = (short)((i + key.Rx) * 7919 % 65536 - 32768);
                plane.UnderlayOrAlloc()[i] = (ushort)(i % 11);
                plane.OverlayOrAlloc()[i] = (ushort)(i % 3);
                plane.OverlayShapeOrAlloc()[i] = (byte)(i % 5);
                plane.OverlayRotationOrAlloc()[i] = (byte)(i / 7);
                plane.SettingsOrAlloc()[i] = (byte)(i % 13 == 0 ? TileSettings.NoDraw : TileSettings.Blocked);
            }
            document.GetRegion(key)!.Planes[1].UnderlayOrAlloc().Fill((ushort)4);
        }

        using var read = Read(document, null);
        Assert.NotEmpty(Build(read, document, new(-3, 2), 0, out _).Positions);
        Assert.Equal(TileRegion.TileCount * 2 * 3, Build(read, document, new(-3, 2), 1, out _).Positions.Length);
    }

    internal static TileRowFrame Replay(TileCommand command)
    {
        int queries = 1;
        var worlds = CellsOracle.Worlds(command, ref queries);
        return TileWorldReplay.Run(command, worlds, TileCellsParityTests.Apply, (in read, live) => Answer(read, command, queries, live));
    }

    private static List<TileRow[]> Answer(in TileVersionHold read, TileCommand command, int at, TileWorldDocument? live)
    {
        Assert.Equal(MeshOracle.BuildOperation, command.Word(0));
        var rows = new List<TileRow[]>();
        while (at < command.Payload.Length / sizeof(uint))
        {
            var region = new RegionCoord(LatticeOracle.Next(command, ref at), LatticeOracle.Next(command, ref at));
            var mesh = Build(read, live, region, LatticeOracle.Next(command, ref at), out var outcome);
            rows.Add(TileProductOutcome.Read(outcome).ToException() is { } error ? TileOutcomeRows.Failure(error) : MeshRows(mesh));
        }
        return rows;
    }

    internal static TileRow[] MeshRows(Mesh mesh) =>
    [
        new(1, TileFieldType.U32, (uint)mesh.Positions.Length), new(2, TileFieldType.U32, (uint)mesh.Indices.Length),
        .. mesh.Positions.SelectMany(at => (TileRow[])[TileRow.Float(3, at.X), TileRow.Float(4, at.Y), TileRow.Float(5, at.Z)]),
        .. mesh.Indices.Select(index => new TileRow(6, TileFieldType.I32, (uint)index)),
    ];

    /// <summary>Sizes and fills on one lease, and compares with the live build unless there is none.</summary>
    internal static Mesh Build(in TileVersionHold read, TileWorldDocument? live, RegionCoord region, int plane,
        out khaoz_tiles_product_outcome outcome)
    {
        ulong lease = read.ProductLease(out var context);
        int status = Fill(lease, context, region, plane, [], [], out var sizes, out _, out var refusal);
        if (status != (int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY) TileNativeRefusal.ThrowIfFailed(status, refusal);
        var positions = new khaoz_tiles_vec3[sizes.positions_required];
        var indices = new int[sizes.indices_required];
        status = Fill(lease, context, region, plane, positions, indices, out var counts, out var failure, out refusal);
        TileNativeRefusal.ThrowIfFailed(status, refusal);
        Assert.Equal((positions.Length, indices.Length), ((int)counts.positions_written, (int)counts.indices_written));
        outcome = failure;
        var mesh = new Mesh([.. positions.Select(at => new Vector3(at.x, at.y, at.z))], indices);
        if (live is not null) TileCellsParityTests.AssertLive(() => LiveMesh(live, region, plane, mesh), failure);
        return mesh;
    }

    private static void LiveMesh(TileWorldDocument live, RegionCoord region, int plane, Mesh mesh)
    {
        var expected = TileGroundTriangles.Build(live, region, plane);
        Assert.Equal(expected.Positions.SelectMany(TileCellsParityTests.Bits), mesh.Positions.SelectMany(TileCellsParityTests.Bits));
        Assert.Equal(expected.Indices, mesh.Indices);
    }

    internal static int Fill(ulong lease, khaoz_tiles_read_context context, RegionCoord region, int plane,
        khaoz_tiles_vec3[] positions, int[] indices, out khaoz_tiles_mesh_counts counts,
        out khaoz_tiles_product_outcome outcome, out khaoz_tiles_refusal refusal)
    {
        fixed (khaoz_tiles_vec3* positionRows = positions)
        fixed (int* indexRows = indices)
        fixed (khaoz_tiles_mesh_counts* sizes = &counts)
        fixed (khaoz_tiles_product_outcome* failure = &outcome)
        fixed (khaoz_tiles_refusal* denial = &refusal)
        {
            var buffers = new khaoz_tiles_mesh_buffers
            {
                positions = positionRows, position_capacity = (uint)positions.Length,
                indices = indexRows, index_capacity = (uint)indices.Length,
            };
            return khaoz_tiles_read_ground_mesh(lease, &context, new() { rx = region.Rx, rz = region.Rz }, plane, &buffers, sizes, failure, denial);
        }
    }
}
