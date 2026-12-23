using System;
using System.Collections.Generic;
using System.Numerics;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

/// <summary>Frozen ClearanceMesh checks and ClearanceSamples points over a payload of meshes.</summary>
internal static class GeometryOracle
{
    internal const int ValidateOperation = 1, SampleOperation = 2;
    private const float MinSamplePitch = 0.01f;

    /// <summary>A checked mesh, or the parameter of the refusal and the element at fault, -1 for the whole list.</summary>
    internal readonly record struct Mesh(string? Parameter, int Element, Vector3[] Positions, int[] Indices, Vector3 Min, Vector3 Max);

    internal static TileCommand[] Cases() =>
    [
        Case(22001, ValidateOperation,
            Shape(Corner(), new uint[0]), Shape(Corner(), Index(0)), Shape(Corner(), Faces(Index(0), Index(1))),
            Shape(Corner(), Faces(Face(0, 1, 2), Index(0))), Shape(new uint[0][], new uint[0]),
            Shape([At(float.NaN, 0f, 0f)], Faces(Face(9, 9, 9), Index(9))), Shape([At(float.NaN, 0f, 0f)], new uint[0])),
        Case(22002, ValidateOperation,
            Shape([At(0f, 0f, 0f), At(float.NaN, 0f, 0f), At(0f, 0f, 1f)], Face(0, 1, 2)),
            Shape([At(0f, 0f, 0f), At(1f, 0f, 0f), At(0f, float.PositiveInfinity, 0f)], Face(0, 1, 2)),
            Shape([At(0f, 0f, float.NegativeInfinity), At(1f, 0f, 0f), At(0f, 0f, 1f)], Face(0, 1, 2)),
            Shape([At(0f, 0f, 0f), At(1f, float.NaN, 0f), At(float.PositiveInfinity, 0f, 1f)], Face(0, 1, 2)),
            Shape([At(0f, 0f, 0f), At(1f, 0f, 0f), At(0f, 0f, 1f), At(0f, 0f, float.NaN)], Face(0, 1, 2)),
            Shape([At(0f, 0f, 0f), At(1f, 0f, 0f), At(0f, 0f, float.NaN)], Face(9, 1, 0))),
        Case(22003, ValidateOperation,
            Shape(Corner(), Face(0, -1, 2)), Shape(Corner(), Face(0, 1, 3)), Shape(Corner(), Face(int.MinValue, 1, 2)),
            Shape(Corner(), Face(0, 1, int.MaxValue)), Shape(Corner(), Faces(Face(0, 1, 2), Face(3, -1, 0))),
            Shape(new uint[0][], Face(0, 0, 0))),
        Case(22004, ValidateOperation,
            Shape([At(-0f, 0f, -0f), At(0f, -0f, -0f), At(0f, 0f, -0f)], Face(0, 1, 2)),
            Shape([At(0f, 0f, 0f), At(1f, 0f, 0f), At(0f, 0f, 1f), At(9f, -8f, 7f)], Face(0, 1, 2)),
            Shape([At(float.MaxValue, -float.MaxValue, float.Epsilon), At(-float.MaxValue, float.MaxValue, -float.Epsilon), At(0f, 0f, 0f)],
                Faces(Face(2, 1, 0), Face(0, 1, 2))),
            Shape([At(2f, 3f, 4f)], Face(0, 0, 0))),
        Case(22005, SampleOperation,
            Sampled(Shape([At(-0f, 4f, 5f), At(0f, 4f, 5f)], Face(0, 1, 1)), Pitch(MinSamplePitch), Pitch(float.MaxValue),
                Pitch(BitConverter.UInt32BitsToSingle(0x3c23d709)), Pitch(0f), Pitch(-0.5f), Pitch(float.NaN), Pitch(float.PositiveInfinity)),
            Sampled(Shape([At(1e-30f, 0f, 0f), At(0f, 1e-30f, 0f), At(0f, 0f, 1e-30f)], Face(0, 1, 2)), Pitch(0.5f)),
            Sampled(Shape([At(1f, 0f, 0f), At(0f, 0f, 0f)], Face(0, 0, 1)), Pitch(0.5f)),
            Sampled(Shape([At(0f, 0f, 0f), At(1f, 0f, 0f), At(0.25f, 0f, 0f)], Face(0, 1, 2)), Pitch(0.5f)),
            Sampled(Shape([At(-0f, 0f, -0f), At(2f, 0f, 0f), At(1f, 0f, -0.0009765625f)], Face(0, 1, 2)), Pitch(0.5f))),
        Case(22006, SampleOperation,
            Sampled(Shape([At(0f, 0f, 0f), At(1f, 2f, 0f), At(2f, 0f, 0f)],
                Faces(Face(0, 1, 2), Face(1, 2, 0), Face(2, 0, 1), Face(2, 1, 0))), Pitch(1.25f)),
            Sampled(Shape([At(0f, 0f, 0f), At(1f, 1f, 0f), At(1f, 0f, 1f)],
                Faces(Face(0, 1, 2), Face(1, 2, 0), Face(2, 0, 1))), Pitch(0.75f)),
            Sampled(Shape([At(1.7f, -0.3f, 0.4f), At(0.6f, 0.9f, -1.1f), At(0.05f, 0.1f, 0.2f)],
                Faces(Face(0, 1, 2), Face(2, 0, 1), Face(1, 2, 0))), Pitch(0.6f))),
        Case(22007, SampleOperation, LongestEdge(BitConverter.UInt32BitsToSingle(0x3e999999))),
        Case(22008, SampleOperation, LongestEdge(0.3f)),
    ];

    internal static TileRow[] Evaluate(in TileCommand input)
    {
        int at = 0, operation = LatticeOracle.Next(input, ref at);
        if (operation != ValidateOperation && operation != SampleOperation) throw new InvalidOperationException();

        var rows = new List<TileRow>();
        for (int meshes = LatticeOracle.Next(input, ref at); meshes > 0; meshes--)
        {
            Mesh mesh = ReadMesh(input, ref at);
            if (operation == ValidateOperation)
            {
                AddMesh(rows, mesh);
                continue;
            }
            if (mesh.Parameter is not null) throw new InvalidOperationException();
            for (int pitches = LatticeOracle.Next(input, ref at); pitches > 0; pitches--)
                AddSamples(rows, mesh, LatticeOracle.Real(input, ref at));
        }
        return rows.ToArray();
    }

    internal static Mesh ReadMesh(in TileCommand input, ref int at)
    {
        Vector3[] positions = ReadPoints(input, ref at);
        var indices = new int[LatticeOracle.Next(input, ref at)];
        for (int i = 0; i < indices.Length; i++) indices[i] = LatticeOracle.Next(input, ref at);
        return Validate(positions, indices);
    }

    internal static Vector3[] ReadPoints(in TileCommand input, ref int at)
    {
        var points = new Vector3[LatticeOracle.Next(input, ref at)];
        for (int i = 0; i < points.Length; i++)
            points[i] = new(LatticeOracle.Real(input, ref at), LatticeOracle.Real(input, ref at), LatticeOracle.Real(input, ref at));
        return points;
    }

    internal static Mesh Validate(Vector3[] positions, int[] indices)
    {
        if (indices.Length % 3 != 0) return Refused("indices", -1);
        if (indices.Length == 0) return Refused("indices", -1);

        var ownPositions = new Vector3[positions.Length];
        var min = new Vector3(float.PositiveInfinity);
        var max = new Vector3(float.NegativeInfinity);
        for (int i = 0; i < ownPositions.Length; i++)
        {
            Vector3 p = positions[i];
            if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z)) return Refused("positions", i);
            ownPositions[i] = p;
            min = Vector3.Min(min, p);
            max = Vector3.Max(max, p);
        }

        var ownIndices = new int[indices.Length];
        for (int i = 0; i < ownIndices.Length; i++)
        {
            int index = indices[i];
            if ((uint)index >= (uint)ownPositions.Length) return Refused("indices", i);
            ownIndices[i] = index;
        }
        return new(null, -1, ownPositions, ownIndices, min, max);
    }

    private static Mesh Refused(string parameter, int element) => new(parameter, element, new Vector3[0], new int[0], default, default);

    private static void AddMesh(List<TileRow> rows, Mesh mesh)
    {
        rows.Add(new(1, TileFieldType.Bool, mesh.Parameter is null ? 1u : 0u));
        rows.Add(TileRow.String(2, TileFieldType.Utf8, mesh.Parameter));
        rows.Add(new(3, TileFieldType.U32, (uint)mesh.Element, Present: mesh.Element >= 0));
        if (mesh.Parameter is not null) return;
        AddVector(rows, 4, mesh.Min);
        AddVector(rows, 7, mesh.Max);
        rows.Add(new(10, TileFieldType.U32, (uint)mesh.Positions.Length));
        for (int i = 0; i < mesh.Positions.Length; i++) AddVector(rows, 11, mesh.Positions[i]);
        rows.Add(new(14, TileFieldType.U32, (uint)mesh.Indices.Length));
        for (int i = 0; i < mesh.Indices.Length; i++) rows.Add(new(15, TileFieldType.I32, (uint)mesh.Indices[i]));
    }

    internal static void AddSamples(List<TileRow> rows, Mesh mesh, float pitch)
    {
        bool accepted = pitch >= MinSamplePitch && float.IsFinite(pitch);
        rows.Add(new(1, TileFieldType.Bool, accepted ? 1u : 0u));
        rows.Add(TileRow.String(2, TileFieldType.Utf8, accepted ? null : "pitch"));
        if (!accepted) return;

        Vector3[] points = Samples(mesh, pitch);
        rows.Add(new(3, TileFieldType.U32, (uint)points.Length));
        for (int i = 0; i < points.Length; i++) AddVector(rows, 4, points[i]);
    }

    /// <summary>The points that ForEachSample visits, in order.</summary>
    internal static Vector3[] Samples(Mesh mesh, float pitch)
    {
        var visited = new List<Vector3>();
        for (int t = 0; t < mesh.Indices.Length; t += 3)
            SampleTriangle(mesh.Positions[mesh.Indices[t]], mesh.Positions[mesh.Indices[t + 1]], mesh.Positions[mesh.Indices[t + 2]], pitch, visited);
        return visited.ToArray();
    }

    private static void SampleTriangle(Vector3 a, Vector3 b, Vector3 c, float pitch, List<Vector3> visited)
    {
        float ab = Vector3.Distance(a, b);
        float bc = Vector3.Distance(b, c);
        float ca = Vector3.Distance(c, a);

        Vector3 start, end, apex;
        float longest;
        if (ab >= bc && ab >= ca)
            (start, end, apex, longest) = (a, b, c, ab);
        else if (bc >= ca)
            (start, end, apex, longest) = (b, c, a, bc);
        else
            (start, end, apex, longest) = (c, a, b, ca);

        if (longest == 0f)
        {
            visited.Add(start);
            return;
        }

        float height = Vector3.Cross(end - start, apex - start).Length() / longest;
        int rows = Steps(height, pitch);
        for (int r = 0; r < rows; r++)
        {
            float s = r / (float)rows;
            Vector3 from = start * (1f - s) + apex * s;
            Vector3 to = end * (1f - s) + apex * s;
            SampleSegment(from, to, Steps(longest * (1f - s), pitch), includeEnds: true, visited);
        }

        visited.Add(apex);
        SampleSegment(start, apex, Steps(Vector3.Distance(start, apex), pitch), includeEnds: false, visited);
        SampleSegment(end, apex, Steps(Vector3.Distance(end, apex), pitch), includeEnds: false, visited);
    }

    private static void SampleSegment(Vector3 from, Vector3 to, int steps, bool includeEnds, List<Vector3> visited)
    {
        if (includeEnds)
            visited.Add(from);
        for (int k = 1; k < steps; k++)
        {
            float w = k / (float)steps;
            visited.Add(from * (1f - w) + to * w);
        }

        if (includeEnds)
            visited.Add(to);
    }

    private static int Steps(float length, float pitch) => Math.Max(1, (int)Math.Ceiling(length / (double)pitch));

    internal static void AddVector(List<TileRow> rows, uint first, Vector3 value)
    {
        rows.Add(TileRow.Float(first, value.X));
        rows.Add(TileRow.Float(first + 1, value.Y));
        rows.Add(TileRow.Float(first + 2, value.Z));
    }

    /// <summary>One triangle whose longest edge runs from the origin along x, two rows high at the finer pitch.</summary>
    private static uint[] LongestEdge(float length) =>
        Sampled(Shape([At(0f, 0f, 0f), At(length, 0f, 0f), At(0.1f, 0.15f, 0f)], Face(0, 1, 2)), Pitch(0.1f), Pitch(0.2f));

    private static uint[][] Corner() => [At(0f, 0f, 0f), At(1f, 0f, 0f), At(0f, 0f, 1f)];

    internal static uint[] At(float x, float y, float z) =>
        [BitConverter.SingleToUInt32Bits(x), BitConverter.SingleToUInt32Bits(y), BitConverter.SingleToUInt32Bits(z)];

    internal static uint[] Index(int index) => [(uint)index];

    private static uint[] Pitch(float pitch) => [BitConverter.SingleToUInt32Bits(pitch)];

    internal static uint[] Face(int a, int b, int c) => [(uint)a, (uint)b, (uint)c];

    internal static uint[] Faces(params uint[][] indices) => MapOracle.Join(indices);

    internal static uint[] Shape(uint[][] positions, uint[] indices) =>
        MapOracle.Join([MapOracle.Counted(positions), [(uint)indices.Length], indices]);

    private static uint[] Sampled(uint[] shape, params uint[][] pitches) => MapOracle.Join([shape, MapOracle.Counted(pitches)]);

    private static TileCommand Case(uint step, uint operation, params uint[][] meshes) =>
        TileOracleInput.Clearance(step, LatticeOracle.Payload(operation, meshes, new uint[0]));
}
