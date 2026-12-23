using System;
using System.Collections.Generic;
using System.Numerics;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.GeometryOracle;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

/// <summary>Frozen ClearanceSolid grids and depths beside the ClearanceSamples points of the same meshes.</summary>
internal static class SolidOracle
{
    internal const uint First = 22100;
    internal const int PrepareOperation = 3, SamplesProduct = 1, SolidProduct = 2;
    private const int Neither = 0, Both = SamplesProduct | SolidProduct, MaxCells = 4_194_304;
    private const float MinCellSize = 0.02f, MaxCellSize = 1f;
    private const double EdgeSlackCells = 1e-4;

    internal readonly record struct Grid(Vector3 Min, float CellSize, int CellsX, int CellsZ, float[] Top, float[] PlanarDepth);

    internal static TileCommand[] Cases() =>
    [
        Case(22100, Ask(Box(), 0.25f, SolidProduct,
            At(-0.25f, 0f, 3.5f), At(-0.25f, 0.9f, 3.5f), At(-0.25f, -0.95f, 3.5f), At(-0.95f, 0f, 3.5f),
            At(-0.25f, -1f, 3.5f), At(-0.25f, 1f, 3.5f), At(-0.25f, -1.5f, 3.5f), At(-0.25f, 1.5f, 3.5f),
            At(-1.5f, 0f, 3.5f), At(1f, 0f, 3.5f), At(-0.25f, 0f, 2.5f), At(-0.25f, 0f, 4.5f),
            At(BitConverter.UInt32BitsToSingle(0x3e7ff973), 0f, 3.5f))),
        Case(22101, Sloped(Neither), Sloped(SamplesProduct), Sloped(SolidProduct), Sloped(Both)),
        Case(22102, Sized(0.01f), Sized(BitConverter.UInt32BitsToSingle(0x3c23d709)), Sized(0.02f),
            Sized(BitConverter.UInt32BitsToSingle(0x3ca3d709)), Sized(1f), Sized(BitConverter.UInt32BitsToSingle(0x3f800001)),
            Sized(0f), Sized(-0.5f), Sized(float.NaN), Sized(float.PositiveInfinity)),
        Case(22103, Apart(At(0f, 0f, 0f), At(4194304.5f, 0f, 0f), 1f), Apart(At(0f, 0f, 0f), At(2048.5f, 0f, 2048.5f), 1f),
            Apart(At(0f, 0f, 0f), At(4294967296f, 0f, 2147483520f), 1f), Apart(At(0f, 0f, 0f), At(4294967296f, 0f, 2147483648f), 1f),
            Apart(At(-0.03125f, 0f, 0f), At(1048576f, 0f, 8f), 1f),
            Apart(At(0f, 0f, 0f), At(BitConverter.UInt32BitsToSingle(0x43fa0001), 0f, 100f), 0.1f),
            Apart(At(-float.MaxValue, 0f, 0f), At(float.MaxValue, 0f, 0f), 1f),
            Apart(At(-float.MaxValue, 0f, 0f), At(float.MaxValue, 0f, 0f), 2f)),
        Case(22104, Slack(4.00005f), Slack(4.0002f)),
        Case(22105, Holed(2, 2), Holed(0, 1)),
        Case(22106, Ask(
            Dots([At(0f, 0f, 0f)], At(0.5f, 2f, 0f), At(2.5f, 0f, 0f)), 1f, SolidProduct,
            At(0.5f, 1f, 0f), At(0.5f, BitConverter.UInt32BitsToSingle(0x3fffffff), 0f), At(0.5f, 2f, 0f), At(0.5f, float.Epsilon, 0f),
            At(0.5f, 0f, 0f), At(0.5f, -0f, 0f), At(0.5f, -float.Epsilon, 0f), At(0.5f, float.NaN, 0f),
            At(0.5f, float.PositiveInfinity, 0f), At(0.5f, float.NegativeInfinity, 0f), At(float.NaN, 1f, 0f), At(0.5f, 1f, float.NaN),
            At(float.PositiveInfinity, 1f, 0f), At(0.5f, 1f, float.NegativeInfinity),
            At(1.5f, 1f, 0f), At(1.5f, float.NaN, 0f), At(2.5f, 0f, 0f)),
            Ask(Dots([At(0f, -1f, 0f)], At(0f, -0f, 0f)), 1f, SolidProduct, At(0f, -0.25f, 0f), At(0f, 0f, 0f))),
        Case(22107, Stretched(4f)),
        Case(22108, Stretched(4194304.5f)),
    ];

    internal static TileRow[] Evaluate(in TileCommand input)
    {
        int at = 0;
        if (LatticeOracle.Next(input, ref at) != PrepareOperation) throw new InvalidOperationException();

        var rows = new List<TileRow>();
        for (int meshes = LatticeOracle.Next(input, ref at); meshes > 0; meshes--)
        {
            Mesh mesh = ReadMesh(input, ref at);
            if (mesh.Parameter is not null) throw new InvalidOperationException();
            float cellSize = LatticeOracle.Real(input, ref at);
            int products = LatticeOracle.Next(input, ref at);
            Vector3[] points = ReadPoints(input, ref at);
            if ((products & SamplesProduct) != 0) AddSamples(rows, mesh, cellSize);
            if ((products & SolidProduct) != 0) AddSolid(rows, mesh, cellSize, points);
        }
        return rows.ToArray();
    }

    private static void AddSolid(List<TileRow> rows, Mesh mesh, float cellSize, Vector3[] points)
    {
        if (!(cellSize >= MinCellSize && cellSize <= MaxCellSize))
        {
            AddOutcome(rows, "cellSize", null);
            return;
        }

        long? refused = RefusedCells(mesh, cellSize);
        AddOutcome(rows, null, refused);
        if (refused.HasValue) return;

        Grid grid = Build(mesh, cellSize);
        for (int i = 0; i < points.Length; i++) rows.Add(TileRow.Float(10, DepthAt(grid, points[i])));
    }

    private static void AddOutcome(List<TileRow> rows, string? parameter, long? cells)
    {
        rows.Add(new(7, TileFieldType.Bool, parameter is null && !cells.HasValue ? 1u : 0u));
        rows.Add(TileRow.String(8, TileFieldType.Utf8, parameter));
        rows.Add(new(9, TileFieldType.I64, (ulong)cells.GetValueOrDefault(), Present: cells.HasValue));
    }

    /// <summary>The cells of a solid past the budget, or null for one that fits.</summary>
    internal static long? RefusedCells(Mesh mesh, float cellSize)
    {
        double countX = AxisCells(mesh.Max.X - mesh.Min.X, cellSize);
        double countZ = AxisCells(mesh.Max.Z - mesh.Min.Z, cellSize);
        double total = countX * countZ;
        if (total > MaxCells) return total >= long.MaxValue ? long.MaxValue : (long)total;
        return null;
    }

    /// <summary>The caller answers for the cell size and the budget.</summary>
    internal static Grid Build(Mesh mesh, float cellSize)
    {
        int cellsX = (int)AxisCells(mesh.Max.X - mesh.Min.X, cellSize), cellsZ = (int)AxisCells(mesh.Max.Z - mesh.Min.Z, cellSize);
        var grid = new Grid(mesh.Min, cellSize, cellsX, cellsZ, new float[cellsX * cellsZ], new float[cellsX * cellsZ]);
        for (int i = 0; i < grid.Top.Length; i++) grid.Top[i] = float.NegativeInfinity;
        Vector3[] samples = Samples(mesh, cellSize / 2f);
        for (int i = 0; i < samples.Length; i++) Mark(grid, samples[i]);
        ComputePlanarDepth(grid);
        return grid;
    }

    internal static float DepthAt(Grid grid, Vector3 local)
    {
        if (!TryCell(grid, local.X - grid.Min.X, grid.CellsX, out int x) || !TryCell(grid, local.Z - grid.Min.Z, grid.CellsZ, out int z))
            return 0f;

        int cell = z * grid.CellsX + x;
        float top = grid.Top[cell];
        float baseY = grid.Min.Y;
        if (float.IsNegativeInfinity(top) || local.Y < baseY || local.Y >= top)
            return 0f;

        return MathF.Min(MathF.Min(top - local.Y, local.Y - baseY), grid.PlanarDepth[cell]);
    }

    private static double AxisCells(float extent, float cellSize) =>
        Math.Max(1d, Math.Ceiling(extent / (double)cellSize - EdgeSlackCells));

    private static bool TryCell(Grid grid, float offset, int cells, out int index)
    {
        double t = offset / (double)grid.CellSize;
        if (!(t >= -EdgeSlackCells && t <= cells + EdgeSlackCells))
        {
            index = -1;
            return false;
        }

        index = ClampedCell(t, cells);
        return true;
    }

    private static int ClampedCell(double t, int cells) => (int)Math.Clamp(Math.Floor(t + EdgeSlackCells), 0d, cells - 1d);

    private static void Mark(Grid grid, Vector3 sample)
    {
        int x = ClampedCell((sample.X - grid.Min.X) / (double)grid.CellSize, grid.CellsX);
        int z = ClampedCell((sample.Z - grid.Min.Z) / (double)grid.CellSize, grid.CellsZ);
        int cell = z * grid.CellsX + x;
        if (sample.Y > grid.Top[cell])
            grid.Top[cell] = sample.Y;
    }

    private static void ComputePlanarDepth(Grid grid)
    {
        int w = grid.CellsX + 2;
        int h = grid.CellsZ + 2;
        var d = new float[w * h];
        const float straight = 1f;
        float diagonal = MathF.Sqrt(2f);

        for (int z = 0; z < grid.CellsZ; z++)
        {
            for (int x = 0; x < grid.CellsX; x++)
            {
                if (!float.IsNegativeInfinity(grid.Top[z * grid.CellsX + x]))
                    d[(z + 1) * w + x + 1] = float.PositiveInfinity;
            }
        }

        for (int z = 1; z < h - 1; z++)
        {
            for (int x = 1; x < w - 1; x++)
            {
                int i = z * w + x;
                if (d[i] == 0f)
                    continue;
                float best = d[i];
                best = MathF.Min(best, d[i - 1] + straight);
                best = MathF.Min(best, d[i - w] + straight);
                best = MathF.Min(best, d[i - w - 1] + diagonal);
                best = MathF.Min(best, d[i - w + 1] + diagonal);
                d[i] = best;
            }
        }

        for (int z = h - 2; z >= 1; z--)
        {
            for (int x = w - 2; x >= 1; x--)
            {
                int i = z * w + x;
                if (d[i] == 0f)
                    continue;
                float best = d[i];
                best = MathF.Min(best, d[i + 1] + straight);
                best = MathF.Min(best, d[i + w] + straight);
                best = MathF.Min(best, d[i + w + 1] + diagonal);
                best = MathF.Min(best, d[i + w - 1] + diagonal);
                d[i] = best;
            }
        }

        float half = grid.CellSize / 2f;
        for (int z = 0; z < grid.CellsZ; z++)
        {
            for (int x = 0; x < grid.CellsX; x++)
            {
                float cells = d[(z + 1) * w + x + 1];
                if (cells > 0f)
                    grid.PlanarDepth[z * grid.CellsX + x] = MathF.Max(0f, cells * grid.CellSize - half);
            }
        }
    }

    /// <summary>The twelve triangles of a box from (-1, -1, 3) to (0.5, 1, 4).</summary>
    private static uint[] Box() => Shape(
        [
            At(-1f, -1f, 3f), At(0.5f, -1f, 3f), At(-1f, -1f, 4f), At(0.5f, -1f, 4f),
            At(-1f, 1f, 3f), At(0.5f, 1f, 3f), At(-1f, 1f, 4f), At(0.5f, 1f, 4f),
        ],
        Faces(Face(0, 1, 3), Face(0, 3, 2), Face(4, 5, 7), Face(4, 7, 6), Face(0, 1, 5), Face(0, 5, 4),
            Face(2, 3, 7), Face(2, 7, 6), Face(0, 2, 6), Face(0, 6, 4), Face(1, 3, 7), Face(1, 7, 5)));

    private static uint[] Sloped(int products) => Ask(
        Shape([At(0f, 0f, 0f), At(1.5f, 1f, 0f), At(0.25f, 2f, 1.25f)], Face(0, 1, 2)), 0.5f, products,
        At(0.25f, 0.5f, 0.25f), At(0.25f, 1.25f, 0.75f), At(1.25f, 0.5f, 0.75f));

    /// <summary>One cell from a point on its floor to one a metre higher.</summary>
    private static uint[] Sized(float cellSize) => Ask(Dots(new uint[0][], At(0f, 0f, 0f), At(0f, 1f, 0f)), cellSize, Both, At(0f, 0.5f, 0f));

    private static uint[] Apart(uint[] from, uint[] to, float cellSize) => Ask(Dots(new uint[0][], from, to), cellSize, Both, new uint[0][]);

    /// <summary>A row of one metre cells with a higher top in each. The dot beside the edge at 2 belongs to the third cell.</summary>
    private static uint[] Slack(float far) => Ask(
        Dots([At(0f, -10f, 0f)], At(0.5f, 1f, 0f), At(1.5f, 1.1f, 0f), At(1.99995f, 1.2f, 0f), At(3.5f, 1.3f, 0f), At(far, 1.35f, 0f)),
        1f, SolidProduct,
        At(-0.0002f, 0.9f, 0f), At(-0.00005f, 0.9f, 0f), At(0.9998f, 0.9f, 0f), At(0.99995f, 0.9f, 0f), At(2.5f, 0.9f, 0f),
        At(3.9998f, 0.9f, 0f), At(4.00005f, 0.9f, 0f), At(4.0002f, 0.9f, 0f),
        At(0.5f, 0.9f, -0.0002f), At(0.5f, 0.9f, -0.00005f), At(0.5f, 0.9f, 1.00005f), At(0.5f, 0.9f, 1.0002f));

    /// <summary>Five by five cells of 0.1, all but one filled from 0 to 10 and asked at half their height.</summary>
    private static uint[] Holed(int holeX, int holeZ)
    {
        var dots = new uint[24][];
        var points = new uint[25][];
        for (int z = 0, dot = 0; z < 5; z++)
            for (int x = 0; x < 5; x++)
            {
                points[z * 5 + x] = Middle(x, 5f, z);
                if (x != holeX || z != holeZ) dots[dot++] = Middle(x, 10f, z);
            }
        return Ask(Dots([At(0f, 0f, 0f), At(0.5f, 0f, 0.5f)], dots), 0.1f, SolidProduct, points);

        static uint[] Middle(int x, float y, int z) => At(x * 0.1f + 0.05f, y, z * 0.1f + 0.05f);
    }

    private static uint[] Stretched(float far) => Ask(
        Shape([At(0f, 0f, 0f), At(1.5f, 1f, 0f), At(0.25f, 2f, 1.25f), At(far, 1f, 0f)], Faces(Face(0, 1, 2), Face(3, 3, 3))), 1f, Both,
        At(0.5f, 0.5f, 0.5f), At(3.5f, 0.75f, 0.5f));

    /// <summary>Positions without a triangle, which only widen the bounds, then one triangle for each dot.</summary>
    internal static uint[] Dots(uint[][] unused, params uint[][] dots)
    {
        var positions = new uint[unused.Length + dots.Length][];
        var faces = new uint[dots.Length][];
        for (int i = 0; i < unused.Length; i++) positions[i] = unused[i];
        for (int i = 0; i < dots.Length; i++)
        {
            int position = unused.Length + i;
            positions[position] = dots[i];
            faces[i] = Face(position, position, position);
        }
        return Shape(positions, Faces(faces));
    }

    private static uint[] Ask(uint[] shape, float cellSize, int products, params uint[][] points) =>
        MapOracle.Join([shape, [BitConverter.SingleToUInt32Bits(cellSize), (uint)products], MapOracle.Counted(points)]);

    private static TileCommand Case(uint step, params uint[][] meshes) =>
        TileOracleInput.Clearance(step, LatticeOracle.Payload(PrepareOperation, meshes, new uint[0]));
}
