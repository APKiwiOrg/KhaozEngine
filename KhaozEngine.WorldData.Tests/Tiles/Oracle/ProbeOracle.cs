using System;
using System.Collections.Generic;
using System.Numerics;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.GeometryOracle;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.LatticeOracle;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

/// <summary>Frozen ClearanceProbe bounds and deepest points, and the inverses behind them, where every .NET form agrees.</summary>
internal static class ProbeOracle
{
    internal const uint First = 22200;
    internal const int BoundsOperation = 4, InvertOperation = 5, ProbeOperation = 6;
    // The W0c yaws of 53.369 and 106.738 degrees clockwise and of a quarter turn, as their cosine and sine.
    private const uint FirstCos = 0x3f18bea6, FirstSin = 0xbf4d704d, SecondCos = 0xbe937436, SecondSin = 0xbf752758;
    private const uint QuarterCos = 0xb33bbd2e, QuarterSin = 0xbf800000;
    // The depth that the first pair of step 22203 finds.
    private const uint BothTurnedDepth = 0x3eca3d70;

    internal readonly record struct Penetration(float Depth, Vector3 WorldPoint);

    internal static TileCommand[] Cases()
    {
        const float small = 1f / (1L << 37), tiny = small * small;
        uint[] still = Moved(0f, 0f, 0f), moved = Moved(3f, 2f, 1f), far = Moved(1000003.3f, 70000.7f, -2000005.7f);
        uint[] east = At(0.25f, 0f, 0.25f), west = At(-0.25f, 0f, 0.25f), high = At(0.25f, 0.5f, 0.25f), low = At(0.25f, -0.5f, 0.25f);
        uint[][] three = [At(0.5f, -0.25f, 1f), At(-1f, 0.5f, 2f), At(2f, 0.125f, -0.5f)];
        return
        [
            Case(22200, BoundsOperation, Under(
                Turned(FirstCos, FirstSin, 10.3f, 1.25f, -7.7f), Turned(QuarterCos, QuarterSin, 10.3f, 1.25f, -7.7f),
                Matrix(new(0.7f, 0.1f, 0.3f, 0f, 0.4f, 0.8f, -0.6f, 0f, -0.9f, 0.2f, 0.5f, 0f, 10.3f, 1.25f, -7.7f, 1f)),
                Matrix(new(0.6f, -0.3f, -0.7f, 0f, 0.9f, 0.4f, 0.2f, 0f, 0.3f, 0.5f, 0.8f, 0f, 10.3f, 1.25f, -7.7f, 1f)))),
            Case(22201, BoundsOperation, Under(
                Turned(FirstCos, FirstSin, 1000003.3f, 1.25f, -2000005.7f),
                Matrix(new(0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, -0f, 0f, 0f, 1f)),
                Moved(float.NaN, 0f, 3f), Moved(float.PositiveInfinity, 0f, -3f), Scaled(3e38f, 1f, 3e38f))),
            Case(22202, InvertOperation,
                Matrix(new(-1f, -0.6f, 1f, 1.1f, -2f, 0.3f, 0f, -0.8f, -0.5f, -0.5f, 0f, 1f, 0.6f, -1.2f, 2f, -0.8f)),
                Matrix(new(1.5f, -0.7f, -0.6f, 0.2f, 1.8f, -1.3f, 1.5f, -1.4f, -0.2f, 1.4f, -0.2f, -0.4f, -1.3f, -1f, 0f, 0f)),
                Matrix(new(1f, 2f, 0.5f, 0.25f, -1f, 1f, 3f, 0.5f, 2f, -0.5f, 1f, 1f, 0.25f, 1f, -2f, 3f)),
                Scaled(0f, 0f, 0f), Matrix(new(1f, 2f, 3f, 4f, 5f, 6f, 7f, 8f, 1f, 2f, 3f, 4f, 2f, 0f, 1f, 5f)),
                Scaled(tiny / 2f, tiny, 1f), Scaled(tiny / 2f, tiny / 2f, 1f), Scaled(1f, 1f, float.NaN)),
            Case(22203, ProbeOperation,
                BothTurned(Bits(0f)),
                Pair([At(0.3f, 0.3f, 0.3f), At(-0.7f, 0.2f, 0.6f)], far, far, Bits(0f)),
                Pair(three, Matrix(new(-0.2f, 0.3f, -0.8f, 0f, 1f, -0.5f, 1.1f, 0f, 0.2f, -0.7f, 0.2f, 0f, 3.6f, -6.9f, -7.1f, 1f)),
                    Matrix(new(-1.3f, -0.3f, -0.9f, 0f, 1f, -0.5f, 1.1f, 0f, -1.4f, 0.1f, 1.9f, 0f, 3.6f, -7.4f, -7f, 1f)), Bits(0f)),
                Pair([At(2.5f, 0f, 0f), At(0f, 1.5f, 0f), At(0f, -1.5f, 0f), At(0f, 1f, 0f), At(0f, -1f, 0f)], moved, moved, Bits(0f))),
            Case(22204, ProbeOperation,
                Pair([high, east, west, low], moved, moved, Bits(0f), Bits(0.5f)), Pair([low, west, east, high], moved, moved, Bits(0f)),
                Pair([At(-1.75f, 0f, 0.25f), low, east], moved, moved, Bits(0f)),
                Pair([high, low], moved, moved, Bits(0.25f)), Pair([low, high], moved, moved, Bits(0.25f))),
            Case(22205, ProbeOperation,
                Pair([east], still, Scaled(0f, 0f, 0f), Bits(0f), Bits(-1f), Bits(float.NaN)), Pair([east], still, Scaled(1f, 0f, 1f), Bits(0f)),
                Pair([east, west], still, Moved(float.NaN, 0f, 0f), Bits(0f), Bits(-1f)),
                Pair([east, west], Moved(float.NaN, 0f, 0f), still, Bits(0f), Bits(-1f)),
                Pair([At(5f, 0f, 0f), At(6f, 0f, 0f)], moved, moved, Bits(-1f), Bits(-float.Epsilon), Bits(-0f), Bits(0f)),
                Pair([high, east], moved, moved, Bits(float.NaN), Bits(float.PositiveInfinity), Bits(float.NegativeInfinity),
                    Bits(1f) + 1, Bits(1f), Bits(1f) - 1)),
            Case(22206, ProbeOperation, BothTurned(BothTurnedDepth)),
            Case(22207, ProbeOperation, BothTurned(BothTurnedDepth - 1)),
        ];

        uint[] BothTurned(uint tolerance) => Pair(three, Turned(SecondCos, SecondSin, -23f, 0.37f, 23.6f),
            Turned(FirstCos, FirstSin, -22.1f, -0.11f, 24.6f), tolerance);
    }

    internal static TileRow[] Evaluate(in TileCommand input)
    {
        int at = 0;
        int operation = Next(input, ref at);
        if (operation != BoundsOperation && operation != InvertOperation && operation != ProbeOperation) throw new InvalidOperationException();

        var rows = new List<TileRow>();
        for (int asked = Next(input, ref at); asked > 0; asked--)
        {
            if (operation == InvertOperation)
            {
                AddInverse(rows, ReadMatrix(input, ref at));
                continue;
            }
            Mesh mesh = ReadMesh(input, ref at);
            if (operation == BoundsOperation)
                for (int matrices = Next(input, ref at); matrices > 0; matrices--) AddBounds(rows, mesh, ReadMatrix(input, ref at));
            else
                AddPair(rows, mesh, input, ref at);
        }
        return rows.ToArray();
    }

    private static Matrix4x4 ReadMatrix(in TileCommand input, ref int at) => new(
        Real(input, ref at), Real(input, ref at), Real(input, ref at), Real(input, ref at),
        Real(input, ref at), Real(input, ref at), Real(input, ref at), Real(input, ref at),
        Real(input, ref at), Real(input, ref at), Real(input, ref at), Real(input, ref at),
        Real(input, ref at), Real(input, ref at), Real(input, ref at), Real(input, ref at));

    private static void AddBounds(List<TileRow> rows, Mesh mesh, Matrix4x4 toWorld)
    {
        PlanarBounds(mesh.Min, mesh.Max, toWorld, out Vector2 min, out Vector2 max);
        rows.Add(TileRow.Float(1, min[0]));
        rows.Add(TileRow.Float(2, min[1]));
        rows.Add(TileRow.Float(3, max[0]));
        rows.Add(TileRow.Float(4, max[1]));
    }

    private static void AddInverse(List<TileRow> rows, Matrix4x4 matrix)
    {
        bool inverted = Matrix4x4.Invert(matrix, out Matrix4x4 inverse);
        rows.Add(new(1, TileFieldType.Bool, inverted ? 1u : 0u));
        for (int i = 0; inverted && i < 16; i++) rows.Add(TileRow.Float((uint)i + 2, inverse[i / 4, i % 4]));
    }

    private static void AddPair(List<TileRow> rows, Mesh subject, in TileCommand input, ref int at)
    {
        Vector3[] points = Samples(subject, Real(input, ref at));
        Matrix4x4 subjectToWorld = ReadMatrix(input, ref at);
        Mesh mesh = ReadMesh(input, ref at);
        SolidOracle.Grid obstacle = SolidOracle.Build(mesh, Real(input, ref at));
        Matrix4x4 obstacleToWorld = ReadMatrix(input, ref at);
        for (int tolerances = Next(input, ref at); tolerances > 0; tolerances--)
        {
            bool inverted = TryDeepest(points, subjectToWorld, obstacle, obstacleToWorld, Real(input, ref at), out Penetration? deepest);
            rows.Add(new(1, TileFieldType.Bool, inverted ? 1u : 0u));
            rows.Add(TileRow.String(2, TileFieldType.Utf8, inverted ? null : "obstacleToWorld"));
            if (!inverted) continue;
            rows.Add(new(3, TileFieldType.Bool, deepest.HasValue ? 1u : 0u));
            if (!deepest.HasValue) continue;
            rows.Add(TileRow.Float(4, deepest.GetValueOrDefault().Depth));
            AddVector(rows, 5, deepest.GetValueOrDefault().WorldPoint);
        }
    }

    internal static bool TryDeepest(Vector3[] points, Matrix4x4 subjectToWorld, SolidOracle.Grid obstacle, Matrix4x4 obstacleToWorld,
        float tolerance, out Penetration? deepest)
    {
        deepest = null;
        if (!Matrix4x4.Invert(obstacleToWorld, out Matrix4x4 worldToObstacle))
            return false;

        float best = tolerance;
        for (int i = 0; i < points.Length; i++)
        {
            Vector3 world = Vector3.Transform(points[i], subjectToWorld);
            float depth = SolidOracle.DepthAt(obstacle, Vector3.Transform(world, worldToObstacle));
            if (depth > best)
            {
                best = depth;
                deepest = new Penetration(depth, world);
            }
        }

        return true;
    }

    internal static void PlanarBounds(Vector3 localMin, Vector3 localMax, Matrix4x4 toWorld, out Vector2 min, out Vector2 max)
    {
        min = new Vector2(float.PositiveInfinity);
        max = new Vector2(float.NegativeInfinity);
        for (int i = 0; i < 8; i++)
        {
            var corner = new Vector3(
                (i & 1) == 0 ? localMin.X : localMax.X,
                (i & 2) == 0 ? localMin.Y : localMax.Y,
                (i & 4) == 0 ? localMin.Z : localMax.Z);
            Vector3 world = Vector3.Transform(corner, toWorld);
            var planar = new Vector2(world.X, world.Z);
            min = Vector2.Min(min, planar);
            max = Vector2.Max(max, planar);
        }
    }

    /// <summary>A box from (-1, -0.5, -2) to (2, 0.25, 4), whose powers of two keep every product exact.</summary>
    private static uint[] Under(params uint[][] matrices) =>
        Join(Shape([At(-1f, -0.5f, -2f), At(2f, 0.25f, 4f)], Face(0, 1, 1)), MapOracle.Counted(matrices));

    /// <summary>Single points against a solid of 8 by 8 cells of 0.5 around the origin, from -1 to 1 in height.</summary>
    private static uint[] Pair(uint[][] points, uint[] subject, uint[] obstacle, params uint[] tolerances) => Join(
        SolidOracle.Dots(new uint[0][], points), [Bits(1f)], subject,
        Shape([At(-2f, 1f, -2f), At(2f, 1f, -2f), At(-2f, 1f, 2f), At(2f, 1f, 2f), At(0f, -1f, 0f)], Faces(Face(0, 1, 2), Face(1, 3, 2))),
        [Bits(0.5f)], obstacle, [(uint)tolerances.Length], tolerances);

    private static uint[] Matrix(Matrix4x4 matrix)
    {
        var words = new uint[16];
        for (int i = 0; i < words.Length; i++) words[i] = Bits(matrix[i / 4, i % 4]);
        return words;
    }

    private static uint[] Moved(float x, float y, float z) => Turned(Bits(1f), 0, x, y, z);

    private static uint[] Scaled(float x, float y, float z) => Matrix(new(x, 0f, 0f, 0f, 0f, y, 0f, 0f, 0f, 0f, z, 0f, 0f, 0f, 0f, 1f));

    private static uint[] Turned(uint cos, uint sin, float x, float y, float z) =>
        [cos, 0, sin ^ 0x80000000, 0, 0, Bits(1f), 0, 0, sin, 0, cos, 0, Bits(x), Bits(y), Bits(z), Bits(1f)];

    private static TileCommand Case(uint step, int operation, params uint[][] asked) =>
        TileOracleInput.Clearance(step, Payload((uint)operation, asked, new uint[0]));
}
