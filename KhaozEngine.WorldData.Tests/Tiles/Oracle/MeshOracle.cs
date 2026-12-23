using System;
using System.Collections.Generic;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.CellsOracle;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.LatticeOracle;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

/// <summary>Frozen region-local ground meshes over the worlds of the cell steps.</summary>
internal static class MeshOracle
{
    internal const uint First = 15100, BuildOperation = 4;
    private const int Size = 64;

    internal static TileCommand[] Cases()
    {
        uint[] low = Seam(20), raised = Seam(130), sides = Join(Ask(0, 0, 0), Ask(1, 0, 0));
        return
        [
            Empty(15100), Missing(15101), Cut(15102), Far(15103),
            Case(15104, [low], sides),
            Case(15105, [low, raised], sides),
        ];
    }

    private static TileCommand Empty(uint step)
    {
        uint[] none = Layer(0, 0);
        uint[] world = Document(2, 1f,
            Block(0, 0, Plane(none, Unset(), Unset(), none, none, none)),
            Block(1, 0, Plane(none, Filled(0), Filled(Road), none, none, none)),
            Block(2, 0, Plane(none, Filled(Soil), none, none, none, Filled(NoDraw)), Bare(Unset())));
        return Case(step, [world], Join(Ask(0, 0, 0), Ask(1, 0, 0), Ask(2, 0, 0), Ask(2, 0, 1)));
    }

    private static TileCommand Missing(uint step)
    {
        uint[] corner = Plane(Filled(0, At(63, 63, 25)), Filled(0, At(63, 63, Soil)), Unset(), Unset(), Unset(), Unset());
        uint[] broken = Plane(Unset(), Filled(0, At(0, 0, Soil), At(2, 0, Soil)), Unset(), Layer(1, 0), Unset(), Unset());
        return Case(step, [Document(2, 1f, Block(0, 0, corner), Block(2, 0, broken))], Join(
            Ask(1, 0, 0), Ask(1, 0, 1), Ask(1, 0, 2), Ask(1, 0, -1), Ask(0, 0, 0), Ask(0, 0, 1), Ask(2, 0, 0)));
    }

    private static TileCommand Cut(uint step)
    {
        uint[] ground = Plane(
            Filled(0, At(7, 1, 60), At(3, 1, 22), At(6, 2, 37), At(1, 2, -15), At(4, 3, 9)),
            Filled(0, At(6, 0, Soil), At(2, 1, Soil), At(4, 1, Soil), At(5, 1, Soil), At(1, 2, Soil), At(3, 2, Soil)),
            Filled(0, At(2, 1, Road), At(4, 1, Road), At(5, 1, Road), At(1, 2, Road), At(3, 2, Road)),
            Filled(0, At(2, 1, CellsOracle.Half), At(4, 1, Quarter), At(5, 1, Quarter), At(1, 2, ThreeQuarter), At(3, 2, Unknown)),
            Filled(0, At(2, 1, 1), At(5, 1, 2), At(1, 2, 3)),
            Filled(0, At(4, 1, NoDraw)));
        uint[] upper = Plane(Unset(), Filled(0, At(6, 0, Soil)), Unset(), Unset(), Unset(), Unset());
        return Case(step, [Document(2, 1f, Block(0, 0, ground, upper))], Join(Ask(0, 0, 0), Ask(0, 0, 1)));
    }

    private static TileCommand Far(uint step)
    {
        const int last = int.MaxValue / Size, least = int.MinValue / Size, wrapped = 1 << 26;
        uint[] tiles = Plane(
            Filled(0, At(11, 7, 157), At(63, 7, 90), At(11, 8, 187), At(63, 8, -35)),
            Filled(0, At(10, 7, Soil), At(63, 7, Soil)), Filled(0, At(10, 7, Road)), Filled(0, At(10, 7, Quarter)), Unset(), Unset());
        return Case(step, [Document(1, 1.3f, Block(0, 0, tiles), Block(-1, -2, tiles), Block(last, least, tiles))],
            Join(Ask(0, 0, 0), Ask(-1, -2, 0), Ask(last, least, 0), Ask(wrapped, 0, 0)));
    }

    private static uint[] Seam(int shared) => Document(1, 1f,
        Block(0, 0, Plane(Filled(0), Filled(0, At(62, 5, Soil), At(63, 5, Soil)), Unset(), Unset(), Unset(), Unset())),
        Block(1, 0, Plane(Filled(0, At(0, 5, shared)), Filled(0, At(0, 5, Soil)), Unset(), Unset(), Unset(), Unset())));

    internal static TileRow[] Evaluate(in TileCommand input)
    {
        if (input.Word(0) != BuildOperation) throw new InvalidOperationException();
        int at = 1;
        Cells[] worlds = CellsOracle.Worlds(input, ref at);
        int queries = at, end = input.Payload.Length / sizeof(uint);
        var rows = new List<TileRow>();
        for (int i = 0; i < worlds.Length; i++)
        {
            for (at = queries; at < end;)
            {
                TileRow[] result = Mesh(worlds[i], input, ref at);
                for (int row = 0; row < result.Length; row++) rows.Add(result[row]);
            }
        }
        return rows.ToArray();
    }

    private static TileRow[] Mesh(Cells world, in TileCommand input, ref int at)
    {
        Key region = Coord(input, ref at);
        int plane = Next(input, ref at);
        try
        {
            Position[] positions = Build(world, region, plane, out int[] indices);
            return MeshRows(positions, indices);
        }
        catch (Exception error)
        {
            return TileOutcomeRows.Failure(error);
        }
    }

    private static TileRow[] MeshRows(Position[] positions, int[] indices)
    {
        var rows = new TileRow[2 + 3 * positions.Length + indices.Length];
        rows[0] = new(1, TileFieldType.U32, (uint)positions.Length);
        rows[1] = new(2, TileFieldType.U32, (uint)indices.Length);
        int next = 2;
        for (int i = 0; i < positions.Length; i++)
        {
            rows[next++] = TileRow.Float(3, positions[i].X);
            rows[next++] = TileRow.Float(4, positions[i].Y);
            rows[next++] = TileRow.Float(5, positions[i].Z);
        }
        for (int i = 0; i < indices.Length; i++) rows[next++] = new(6, TileFieldType.I32, (uint)indices[i]);
        return rows;
    }

    private static Position[] Build(Cells world, Key region, int plane, out int[] indices)
    {
        var positions = new List<Position>();
        var triangles = new Triangle[MaxTriangles];
        int originX = region.Rx * Size;
        int originZ = region.Rz * Size;
        for (int lz = 0; lz < Size; lz++)
            for (int lx = 0; lx < Size; lx++)
            {
                int x = originX + lx;
                int z = originZ + lz;
                if (!TryDescribe(world, x, z, plane, out Cell cell, triangles, includeNoDraw: false)) continue;

                for (int i = 0; i < cell.TriangleCount; i++)
                {
                    positions.Add(LatticePosition(world, x, z, plane, triangles[i].A, originX, originZ));
                    positions.Add(LatticePosition(world, x, z, plane, triangles[i].B, originX, originZ));
                    positions.Add(LatticePosition(world, x, z, plane, triangles[i].C, originX, originZ));
                }
            }

        Position[] placed = positions.ToArray();
        indices = new int[placed.Length];
        for (int i = 0; i < indices.Length; i++) indices[i] = i;
        return placed;
    }

    private static uint[] Ask(int rx, int rz, int plane) => [Word(rx), Word(rz), Word(plane)];

    private static TileCommand Case(uint step, uint[][] worlds, uint[] queries) =>
        TileOracleInput.Ground(step, Payload(BuildOperation, worlds, queries));
}
