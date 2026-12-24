using System;
using System.Collections.Generic;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.CellsOracle;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.LatticeOracle;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

/// <summary>Frozen samples of the drawn ground over the worlds of the cell steps, alone or beside the bilinear height.</summary>
internal static class DrawnOracle
{
    internal const uint First = 15200, GroundOperation = 5, BothOperation = 6;

    private readonly record struct Drawn(Point PlanA, Point PlanB, Point PlanC, Position A, Position B, Position C);

    /// <summary>The corner heights of one tile in centimetres.</summary>
    private readonly record struct Slope(int X, int Z, int Sw, int Se, int Nw, int Ne);

    internal static TileCommand[] Cases()
    {
        uint[] low = Saddle(-42), raised = Saddle(187);
        uint[] points = Join(Ask(0.4f, -0.4f), Ask(0.65f, -0.65f), Ask(1.1f, -0.9f), Ask(1.4f, -1.5f));
        return
        [
            Splits(15200), Fans(15201), Clamped(15202), Outside(15203), Undrawn(15204), Beside(15205),
            Case(15206, GroundOperation, [low], points),
            Case(15207, GroundOperation, [low, raised], points),
        ];
    }

    private static TileCommand Splits(uint step)
    {
        uint[] ground = Covered(Sloped(0, new(0, 0, 13, 157, 211, -42), new(4, 0, 13, 157, 211, 20)), Filled(Soil));
        return Case(step, GroundOperation, [Document(1, 1f, Block(0, 0, ground))], Join(Points(0f), Points(4f)));

        static uint[] Points(float x) => Join(
            Ask(x, 0f), Ask(x + 0.5f, 0f), Ask(x, -0.5f), Ask(x + 0.5f, -0.5f),
            Ask(x + 0.40625f, -0.59375f), Ask(x + 0.78125f, -0.21875f), Ask(x + 0.71875f, -0.71875f),
            Ask(x + 0.25f, -0.125f), Ask(x + 0.75f, -0.875f));
    }

    private static TileCommand Fans(uint step)
    {
        const int tiles = 6, bare = 5;
        var slopes = new Slope[tiles];
        var overlay = new uint[bare][];
        var shape = new uint[tiles][];
        var rotation = new uint[tiles][];
        var queries = new uint[tiles][];
        for (int i = 0; i < tiles; i++)
        {
            int x = 2 * i;
            slopes[i] = new(x, 0, 160, 216, -69, 271);
            if (i < bare) overlay[i] = At(x, 0, Road);
            shape[i] = At(x, 0, i == 4 ? ThreeQuarter : Quarter);
            rotation[i] = At(x, 0, i % 4);
            queries[i] = Join(
                Ask(x + 0.125f, -0.375f), Ask(x + 0.375f, -0.125f), Ask(x + 0.125f, -0.625f), Ask(x + 0.375f, -0.875f),
                Ask(x + 0.625f, -0.875f), Ask(x + 0.875f, -0.625f), Ask(x + 0.625f, -0.125f), Ask(x + 0.875f, -0.375f),
                Ask(x + 0.5f, -0.5f), Ask(x + 0.5f, 0f));
        }
        uint[] ground = Plane(Sloped(0, slopes), Filled(Soil), Filled(0, overlay), Filled(0, shape), Filled(0, rotation), Unset());
        return Case(step, GroundOperation, [Document(1, 1f, Block(0, 0, ground))], Join(queries));
    }

    private static TileCommand Clamped(uint step)
    {
        // This far behind a tile's edge, a point is on the tile before it and rounds to the far edge of that tile.
        const float behind = 1e-9f;
        uint[] home = Sloped(0, new(0, 0, 3000, 7, 7, -900), new(4, 0, -3000, 7, 7, 900),
            new(0, 10, 13, 0, 32767, 0), new(20, 0, 13, 32767, 0, 0));
        uint[] west = Filled(0, At(63, 10, short.MinValue), At(63, 11, 13));
        uint[] south = Filled(0, At(20, 63, short.MinValue), At(21, 63, 13));
        uint[] world = Document(1, 1f, Block(0, 0, Covered(home, Filled(Soil))), Block(-1, 0, Covered(west, Filled(Soil))),
            Block(0, -1, Covered(south, Filled(Soil))));
        return Case(step, GroundOperation, [world], Join(
            Ask(0.25f, -0.75f), Ask(0.75f, -0.25f), Ask(0.25f, -0.25f), Ask(4.40625f, -0.59375f), Ask(4.59375f, -0.40625f),
            Ask(-behind, -10f), Ask(0f, -10f), Ask(20f, behind), Ask(20f, 0f),
            Ask(0f, 0f), Ask(-0.0f, 0f), Ask(0f, -0.0f), Ask(-0.0f, -0.0f)));
    }

    private static TileCommand Outside(uint step)
    {
        // Tiles are half a metre, so the signed tile range ends at 2^30 metres. Floats are 64 apart below that and 128 above.
        const float limit = 1 << 30, inside = limit - 64f, past = limit + 128f;
        const int last = int.MaxValue / 64, least = int.MinValue / 64;
        uint[] world = Document(2, 0.5f,
            Block(0, 0, Level(170), Covered(Unset(), Filled(Soil))),
            Block(last - 1, 0, Level(110)), Block(last, 0, Level(120)), Block(least, 0, Level(130)),
            Block(0, last - 1, Level(140)), Block(0, last, Level(150)), Block(0, least, Level(160)));
        return Case(step, GroundOperation, [world], Join(
            Ask(inside, -0.25f), Ask(limit, -0.25f), Ask(past, -0.25f), Ask(-limit, -0.25f), Ask(-past, -0.25f),
            Ask(0.25f, -inside), Ask(0.25f, -limit), Ask(0.25f, -past), Ask(0.25f, limit), Ask(0.25f, past),
            Ask(float.NaN, -0.25f), Ask(0.25f, float.NaN), Ask(float.PositiveInfinity, -0.25f), Ask(float.NegativeInfinity, -0.25f),
            Ask(0.25f, float.PositiveInfinity), Ask(0.25f, float.NegativeInfinity),
            Join(Ask(0.25f, -0.25f), Ask(0.25f, -0.25f, 1), Ask(0.25f, -0.25f, 2), Ask(0.25f, -0.25f, -1),
                Ask(0.25f, -0.25f, int.MaxValue), Ask(0.25f, -0.25f, int.MinValue))));
    }

    private static TileCommand Undrawn(uint step)
    {
        uint[] none = Layer(0, 0), marked = Filled(0, At(4, 0, NoDraw));
        uint[] world = Document(2, 1f,
            Block(0, 0, Plane(Filled(25), Filled(Soil, At(2, 0, 0)), Unset(), Unset(), Unset(), marked), Bare(Unset())),
            Block(2, 0, Plane(none, Filled(Soil, At(2, 0, 0)), none, none, none, marked)),
            Block(4, 0, Level(35)),
            Block(8, 0, Plane(Unset(), Layer(1, Soil), Unset(), Unset(), Unset(), Unset())));
        return Case(step, GroundOperation, [world], Join(
            Ask(1.5f, -0.5f), Ask(2.5f, -0.5f), Ask(4.5f, -0.5f), Ask(5.5f, -0.5f), Ask(1.5f, -0.5f, 1),
            Ask(130.5f, -0.5f), Ask(132.5f, -0.5f), Ask(133.5f, -0.5f), Ask(256.5f, -0.5f), Ask(256.5f, -0.5f, 1),
            Ask(384.5f, -0.5f), Ask(384.5f, -0.5f, 1), Ask(512.5f, -0.5f), Ask(513.5f, -0.5f)));
    }

    private static TileCommand Beside(uint step)
    {
        const float past = 2147483648f;
        uint[] heights = Sloped(25, new(0, 0, 13, 157, 211, -42), new(6, 0, 40, 90, 10, 70));
        uint[] world = Document(1, 1f,
            Block(0, 0, Plane(heights, Filled(Soil, At(8, 0, 0)), Unset(), Unset(), Unset(), Filled(0, At(6, 0, NoDraw)))),
            Block(2, 0, Covered(Layer(66, 45), Filled(Soil))));
        return Case(step, BothOperation, [world], Join(
            Ask(0.5f, -0.5f), Ask(0.25f, -0.25f), Ask(4.5f, -0.5f), Ask(6.5f, -0.5f), Ask(8.5f, -0.5f), Ask(100.5f, -0.5f),
            Ask(4.5f, -0.5f, 1), Ask(4.5f, -0.5f, -1), Ask(float.NaN, -0.5f), Ask(past, -0.5f), Ask(128.5f, -0.5f), Ask(129.5f, -0.5f)));
    }

    private static uint[] Saddle(int northEast) => Document(1, 1.3f, Block(0, 0, Covered(
        Filled(0, At(0, 0, 13), At(1, 0, 157), At(0, 1, 211), At(1, 1, northEast)), Filled(0, At(0, 0, Soil), At(1, 1, Soil)))));

    internal static TileRow[] Evaluate(in TileCommand input)
    {
        uint operation = input.Word(0);
        if (operation is not (GroundOperation or BothOperation)) throw new InvalidOperationException();
        int at = 1;
        Cells[] worlds = CellsOracle.Worlds(input, ref at);
        int queries = at, end = input.Payload.Length / sizeof(uint);
        var rows = new List<TileRow>();
        for (int i = 0; i < worlds.Length; i++)
        {
            for (at = queries; at < end;)
            {
                float x = Real(input, ref at), z = Real(input, ref at);
                int plane = Next(input, ref at);
                Add(rows, Ground(worlds[i], x, z, plane));
                if (operation == BothOperation) Add(rows, Bilinear(worlds[i], x, z, plane));
            }
        }
        return rows.ToArray();
    }

    private static void Add(List<TileRow> rows, TileRow[] result)
    {
        for (int i = 0; i < result.Length; i++) rows.Add(result[i]);
    }

    private static TileRow[] Ground(Cells world, float x, float z, int plane)
    {
        try
        {
            bool found = TrySample(world, x, z, plane, out float height);
            return [new(1, TileFieldType.Bool, found ? 1u : 0u), TileRow.Float(2, height)];
        }
        catch (Exception error)
        {
            return TileOutcomeRows.Failure(error);
        }
    }

    private static TileRow[] Bilinear(Cells world, float x, float z, int plane)
    {
        try
        {
            return [TileRow.Float(3, HeightAt(world.Heights, x, z, plane))];
        }
        catch (Exception error)
        {
            return TileOutcomeRows.Failure(error);
        }
    }

    private static bool TrySample(Cells world, float worldX, float worldZ, int plane, out float height)
    {
        height = 0f;
        if ((uint)plane >= (uint)world.Heights.PlaneCount) return false;

        float tileX = worldX / world.Heights.TileSize;
        float tileZ = -worldZ / world.Heights.TileSize;
        if (!(tileX >= int.MinValue && tileX < (float)int.MaxValue &&
              tileZ >= int.MinValue && tileZ < (float)int.MaxValue)) return false;

        int x = (int)MathF.Floor(tileX), z = (int)MathF.Floor(tileZ);
        var triangles = new Drawn[MaxTriangles];
        int count = Describe(world, x, z, plane, triangles);
        int selected = Select(triangles, count, tileX - x, tileZ - z, out Position weights);
        if (selected < 0) return false;
        height = Height(triangles[selected], weights);
        return true;
    }

    private static int Describe(Cells world, int x, int z, int plane, Drawn[] output)
    {
        var layout = new Triangle[MaxTriangles];
        if (!TryDescribe(world, x, z, plane, out Cell cell, layout, includeNoDraw: false)) return 0;
        for (int i = 0; i < cell.TriangleCount; i++)
        {
            Triangle t = layout[i];
            output[i] = new(t.A, t.B, t.C,
                LatticePosition(world, x, z, plane, t.A, x, z),
                LatticePosition(world, x, z, plane, t.B, x, z),
                LatticePosition(world, x, z, plane, t.C, x, z));
        }
        return cell.TriangleCount;
    }

    private static int Select(Drawn[] triangles, int count, float pointX, float pointZ, out Position weights)
    {
        int best = -1;
        float bestMinimum = float.NegativeInfinity;
        weights = default;
        for (int i = 0; i < count; i++)
        {
            Position candidate = Weights(triangles[i], pointX, pointZ);
            float minimum = MathF.Min(candidate.X, MathF.Min(candidate.Y, candidate.Z));
            if (minimum <= bestMinimum) continue;
            best = i;
            bestMinimum = minimum;
            weights = candidate;
        }
        return best;
    }

    private static Position Weights(Drawn triangle, float x, float z)
    {
        float aX = LocalX(triangle.PlanA), aZ = LocalZ(triangle.PlanA);
        float abX = LocalX(triangle.PlanB) - aX, abZ = LocalZ(triangle.PlanB) - aZ;
        float acX = LocalX(triangle.PlanC) - aX, acZ = LocalZ(triangle.PlanC) - aZ;
        float dx = x - aX, dz = z - aZ;
        float determinant = abX * acZ - acX * abZ;
        float b = (dx * acZ - acX * dz) / determinant;
        float c = (abX * dz - dx * abZ) / determinant;
        return new(1f - b - c, b, c);
    }

    private static float Height(Drawn triangle, Position weights)
    {
        float a = triangle.A.Y;
        float height = a + weights.Y * (triangle.B.Y - a) + weights.Z * (triangle.C.Y - a);
        return Math.Clamp(height, MathF.Min(triangle.A.Y, MathF.Min(triangle.B.Y, triangle.C.Y)),
            MathF.Max(triangle.A.Y, MathF.Max(triangle.B.Y, triangle.C.Y)));
    }

    private static uint[] Sloped(int fill, params Slope[] tiles)
    {
        var edits = new uint[4 * tiles.Length][];
        for (int i = 0; i < tiles.Length; i++)
        {
            Slope tile = tiles[i];
            edits[4 * i] = At(tile.X, tile.Z, tile.Sw);
            edits[4 * i + 1] = At(tile.X + 1, tile.Z, tile.Se);
            edits[4 * i + 2] = At(tile.X, tile.Z + 1, tile.Nw);
            edits[4 * i + 3] = At(tile.X + 1, tile.Z + 1, tile.Ne);
        }
        return Filled(fill, edits);
    }

    private static uint[] Covered(uint[] heights, uint[] underlay) => Plane(heights, underlay, Unset(), Unset(), Unset(), Unset());

    private static uint[] Level(int cm) => Covered(Filled(cm), Filled(Soil));

    private static uint[] Ask(float x, float z, int plane = 0) => [Bits(x), Bits(z), Word(plane)];

    private static TileCommand Case(uint step, uint operation, uint[][] worlds, uint[] queries) =>
        TileOracleInput.Ground(step, Payload(operation, worlds, queries));
}
