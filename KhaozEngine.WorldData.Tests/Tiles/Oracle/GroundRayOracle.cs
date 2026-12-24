using System;
using System.Collections.Generic;
using System.Numerics;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.CellsOracle;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.LatticeOracle;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

/// <summary>Frozen unfiltered ground rays over the worlds of the cell steps.</summary>
internal static class GroundRayOracle
{
    internal const uint First = 15300, RaycastOperation = 7;
    private const float Reach = 10f;

    internal static readonly Vector3 Down = new(0f, -1f, 0f);
    private static readonly Vector3 Up = new(0f, 1f, 0f);

    internal readonly record struct Hit(int X, int Z, int Plane, Vector3 Point, float Distance);

    internal static TileCommand[] Cases()
    {
        uint[] crossing = Crossing(0), opened = Crossing(Soil);
        uint[] crossings = Join(
            Ask(new(10.5f, 0.5f, -10.5f), new(1f, -1f, -1f)), Ask(new(20.5f, 0.5f, -10.5f), new(1f, -1f, -1f)),
            Ask(new(30.5f, 2f, -10.5f), Down), Ask(new(30.5f, -2f, -10.5f), Up));
        return
        [
            Faces(15300), Edges(15301), Directions(15302), Limits(15303), March(15304), Holes(15305),
            Missing(15306, default), Missing(15307, Down),
            Case(15308, [crossing], crossings),
            Case(15309, [crossing, opened], crossings),
        ];
    }

    private static TileCommand Faces(uint step)
    {
        uint[] heights = Filled(0,
            At(0, 0, 13), At(1, 0, 157), At(0, 1, 211), At(1, 1, -42), At(4, 0, 13), At(5, 0, 157), At(4, 1, 211), At(5, 1, 20),
            At(8, 0, 100), At(9, 1, 100), At(12, 0, 160), At(13, 0, 216), At(12, 1, -69), At(13, 1, 271));
        uint[] ground = Plane(heights, Filled(Soil), Filled(0, At(12, 0, Road)), Filled(0, At(12, 0, Quarter)), Unset(),
            Filled(0, At(12, 0, NoDraw)));
        return Case(step, [Document(1, 1f, Block(0, 0, ground))], Join(
            Through(0f), Through(4f), Ask(new(0.25f, 5f, -0.125f), Up),
            Ask(new(8.875f, 0.5f, -0.125f), new(-1f, 0f, -1f)), Ask(new(8.125f, 0.5f, -0.875f), new(1f, 0f, 1f)),
            Ask(new(8.5f, 1f, -0.5f), new(1f, 0f, 0f)), Ask(new(8.5f, 1f, -0.5f), new(-1f, 0f, 0f)),
            Ask(new(8f, 1f, 0f), new(0f, -1f, 1f)),
            Ask(new(12.25f, 5f, -0.125f), Down), Ask(new(12.5f, 5f, -0.5f), Down),
            Ask(new(-1.8f, 2.4f, -1.1f), new(2.6f, -1.2f, 0.6f)), Ask(new(-0.3f, 2.3f, 0.7f), new(2.9f, -0.6f, -0.4f))));

        static uint[] Through(float x) => Join(
            Ask(new(x + 0.25f, 5f, -0.125f), Down), Ask(new(x + 0.25f, -5f, -0.125f), Up),
            Ask(new(x + 0.75f, 5f, -0.875f), Down), Ask(new(x + 0.75f, -5f, -0.875f), Up));
    }

    private static TileCommand Edges(uint step)
    {
        // The slack is 1e-5 of a tile, and each ray drops 45 degrees onto level zero just inside it or just outside.
        uint[] ground = Covered(Filled(0, At(22, 0, short.MaxValue), At(22, 1, short.MaxValue)),
            Filled(0, At(4, 4, Soil), At(20, 0, Soil), At(21, 0, Soil)));
        Vector3 south = new(0f, -1f, 1f), east = new(1f, -1f, 0f), north = new(0f, -1f, -1f), west = new(-1f, -1f, 0f);
        Vector3 cliff = new(20.750008f, 0.25f, -0.5f);
        return Case(step, [Document(1, 1f, Block(0, 0, ground))], Join(
            Ask(new(4.5f, 0.25f, -4.249992f), south), Ask(new(4.5f, 0.25f, -4.249987f), south),
            Ask(new(4.750008f, 0.25f, -4.5f), east), Ask(new(4.750013f, 0.25f, -4.5f), east),
            Ask(new(4.5f, 0.25f, -4.750008f), north), Ask(new(4.5f, 0.25f, -4.750013f), north),
            Ask(new(4.249992f, 0.25f, -4.5f), west), Ask(new(4.249987f, 0.25f, -4.5f), west),
            Ask(new(4.750003f, 0.25f, -4.249995f), new(1f, -1f, 1f)), Ask(new(4.750007f, 0.25f, -4.249992f), new(1f, -1f, 1f)),
            Ask(cliff, east), Ask(cliff, east, 0.35355f)));
    }

    private static TileCommand Directions(uint step)
    {
        const float vertical = 1e-6f, axis = 1e-9f, determinant = 1e-9f, dip = 1f / 16384f;
        uint[] world = Document(1, 1f, Block(0, 0, Covered(Filled(0), Filled(Soil, At(10, 10, 0)))));
        Vector3 above = new(3.5f, 5f, -3.5f), beside = new(Before(11f), 2f, -10.5f), edge = new(1e-8f, 16f * dip, -10.5f);
        Vector3 skimming = new(3.25f, 0.5f * determinant, -3.5f);
        return Case(step, [world], Join(
            Ask(above, default), Ask(above, new(0f, -Before(1e-6f), 0f)), Ask(above, new(0f, -1e-6f, 0f)),
            Ask(above, new(0f, -1e19f, 0f)), Ask(above, new(0f, -2e19f, 0f)),
            Ask(above, new(0f, float.NegativeInfinity, 0f)), Ask(above, new(0f, float.NaN, 0f)), Ask(above, new(0f, float.NaN, 0f), plane: 1),
            Ask(new(3.5f, 0.5f, -3.5f), new(1f, 0f, 0f)), Ask(new(3.5f, 0f, -3.5f), new(1f, 0f, 0f)),
            Ask(skimming, new(1f, -Before(determinant), 0f)), Ask(skimming, new(1f, -determinant, 0f)),
            Ask(beside, new(Before(vertical), -1f, 0f)), Ask(beside, new(vertical, -1f, 0f)),
            Ask(edge, new(-Before(axis), -dip, -1f), 20f), Ask(edge, new(-axis, -dip, -1f), 20f)));
    }

    private static TileCommand Limits(uint step)
    {
        const int wall = 99999 / 64;
        const float crossing = 0.625f, height = 5f, far = 200000f;
        uint[] world = Document(1, 1f,
            Block(0, 0, Covered(Filled(0), Filled(Soil, At(4, 4, 0)))),
            Block(wall, 0, Covered(Filled(0, At(32, 0, 200), At(32, 1, 200)), Filled(0, At(31, 0, Soil)))));
        Vector3 leaving = new(4.5f, 0.375f, -4.5f), slanted = new(4f, -3f, 0f), above = new(3.5f, height, -3.5f), on = new(3.5f, 0f, -3.5f);
        return Case(step, [world], Join(
            Ask(leaving, slanted, Before(crossing)), Ask(leaving, slanted, crossing), Ask(leaving, slanted, After(crossing)),
            Ask(above, Down, Before(height)), Ask(above, Down, height), Ask(on, Down, 0f), Ask(on, Down, -1f),
            Ask(above, Down, float.NaN), Ask(above, Down, float.PositiveInfinity),
            Ask(above, Down, -1f, plane: 1), Ask(above, Down, float.NaN, plane: 1),
            Ask(new(0.5f, 1f, -0.5f), new(1f, 0f, 0f), far), Ask(new(-0.5f, 1f, -0.5f), new(1f, 0f, 0f), far)));
    }

    private static TileCommand March(uint step)
    {
        const float size = 1.3f, limit = 2147483648f * size;
        const int last = int.MaxValue / 64, first = int.MinValue / 64, million = 1000003 / 64;
        uint[] edge = Covered(Unset(), Filled(0, At(63, 5, Soil)));
        uint[] world = Document(1, size,
            Block(0, 0, Covered(Unset(), Filled(0, At(10, 11, Soil), At(20, 11, Soil), At(30, 9, Soil), At(40, 9, Soil)))),
            Block(-1, 0, edge), Block(-1, -1, Covered(Unset(), Filled(0, At(63, 63, Soil)))),
            Block(million, 0, Covered(Filled(0, At(3, 5, 13), At(4, 5, 157), At(3, 6, 211), At(4, 6, -42)),
                Filled(0, At(2, 5, Soil), At(3, 5, Soil)))),
            Block(last, 0, edge), Block(first, 0, Covered(Unset(), Layer(5 * 64 + 50, 0))));
        return Case(step, [world], Join(
            Ask(new(10.5f * size, 0.5f * size, -10.5f * size), new(1f, -1f, -1f)),
            Ask(new(20.5f * size, 0.5f * size, -10.5f * size), new(-1f, -1f, -1f)),
            Ask(new(30.5f * size, 0.5f * size, -10.5f * size), new(1f, -1f, 1f)),
            Ask(new(40.5f * size, 0.5f * size, -10.5f * size), new(-1f, -1f, 1f)),
            Ask(new(-0.5f * size, 2f, 0.75f * size), Down), Ask(new(0f, 0.5f, -5.25f * size), new(-1f, -1f, 0f)),
            Ask(new(1000003.5f * size, 5f, -5.25f * size), Down), Ask(new(1000000.5f * size, 2f, -5.25f * size), new(1f, -0.5f, -0.02f)),
            Ask(new(limit, 2f, -5.5f * size), Down), Ask(new(-limit, 2f, -5.5f * size), new(-1f, -1f, 0f)),
            Ask(new(limit, 1f, -5.5f * size), new(1f, 0f, 0f))));
    }

    private static TileCommand Holes(uint step)
    {
        uint[] world = Document(2, 1f,
            Block(0, 0, Covered(Unset(), Filled(Soil, At(4, 4, 0), At(5, 4, 0))), Covered(Unset(), Filled(0, At(8, 4, Soil)))),
            Block(2, 0, Plane(Unset(), Filled(Soil), Unset(), Unset(), Unset(), Layer(0, 0))),
            Block(4, 0, Covered(Layer(66, 0), Filled(Soil)), Bare(Unset())),
            Block(6, 0, Covered(Unset(), Layer(1, Soil)), Bare(Unset())));
        Vector3 east = new(2f, -1f, 0f);
        return Case(step, [world], Join(
            Ask(new(4.5f, 1f, -4.5f), Down), Ask(new(4.5f, 1f, -4.5f), east),
            Ask(new(8.5f, 5f, -4.5f), Down, plane: 1), Ask(new(9.5f, 5f, -4.5f), Down, plane: 1),
            Ask(new(126.5f, 1f, -4.5f), Down), Ask(new(126.5f, 1f, -4.5f), east), Ask(new(126.5f, 1f, -4.5f), east, plane: 1),
            Ask(new(256.5f, 0.125f, -0.5f), east), Ask(new(256.5f, 1f, -0.5f), east),
            Ask(new(384.5f, 0.125f, -0.5f), east), Ask(new(384.5f, 1f, -0.5f), east),
            Ask(new(float.NaN, 1f, -4.5f), Down), Ask(new(float.NaN, 1f, -4.5f), Down, plane: 2),
            Ask(new(float.PositiveInfinity, 1f, -4.5f), Down), Ask(new(float.PositiveInfinity, 1f, -4.5f), Down, plane: -1)));
    }

    private static TileCommand Missing(uint step, Vector3 direction)
    {
        Vector3 above = new(3.5f, 5f, -3.5f);
        return Case(step, [Document(1, 1f, Block(0, 0, Covered(Unset(), Filled(Soil))))],
            Join(Ask(above, direction), Ask(above, direction, plane: 1), Ask(above, direction, plane: -1)));
    }

    private static uint[] Crossing(int side) =>
        Document(1, 1f, Block(0, 0, Covered(Unset(), Filled(0, At(10, 11, side), At(21, 10, Soil), At(30, 10, Soil)))));

    internal static TileRow[] Evaluate(in TileCommand input)
    {
        if (input.Word(0) != RaycastOperation) throw new InvalidOperationException();
        int at = 1;
        Cells[] worlds = CellsOracle.Worlds(input, ref at);
        int queries = at, end = input.Payload.Length / sizeof(uint);
        var rows = new List<TileRow>();
        for (int i = 0; i < worlds.Length; i++)
        {
            for (at = queries; at < end;)
            {
                TileRow[] result = Cast(worlds[i], input, ref at);
                for (int row = 0; row < result.Length; row++) rows.Add(result[row]);
            }
        }
        return rows.ToArray();
    }

    internal static Vector3 Vector(in TileCommand input, ref int at)
    {
        float x = Real(input, ref at), y = Real(input, ref at);
        return new(x, y, Real(input, ref at));
    }

    private static TileRow[] Cast(Cells world, in TileCommand input, ref int at)
    {
        Vector3 origin = Vector(input, ref at), direction = Vector(input, ref at);
        float maxDistance = Real(input, ref at);
        int plane = Next(input, ref at);
        try
        {
            bool found = Pick(world, plane, origin, direction, maxDistance, out Hit hit);
            return HitRows(found, hit);
        }
        catch (Exception error)
        {
            return TileOutcomeRows.Failure(error);
        }
    }

    internal static TileRow[] HitRows(bool found, Hit hit) =>
    [
        new(1, TileFieldType.Bool, found ? 1u : 0u),
        new(2, TileFieldType.I32, (uint)hit.X, Present: found), new(3, TileFieldType.I32, (uint)hit.Z, Present: found),
        new(4, TileFieldType.I32, (uint)hit.Plane, Present: found),
        new(5, TileFieldType.F32, Bits(hit.Point.X), Present: found), new(6, TileFieldType.F32, Bits(hit.Point.Y), Present: found),
        new(7, TileFieldType.F32, Bits(hit.Point.Z), Present: found), new(8, TileFieldType.F32, Bits(hit.Distance), Present: found),
    ];

    private static bool Pick(Cells world, int plane, Vector3 origin, Vector3 direction, float maxDistance, out Hit hit)
    {
        hit = default;
        if (direction.LengthSquared() < 1e-12f) return false;
        Vector3 dir = Vector3.Normalize(direction);
        float ts = world.Heights.TileSize;

        float px = origin.X / ts, pz = -origin.Z / ts;
        int tx = (int)MathF.Floor(px), tz = (int)MathF.Floor(pz);
        float dx = dir.X / ts, dz = -dir.Z / ts;
        bool vertical = MathF.Abs(dx) < 1e-6f && MathF.Abs(dz) < 1e-6f;
        int stepX = dx > 0 ? 1 : -1, stepZ = dz > 0 ? 1 : -1;
        float tDeltaX = MathF.Abs(dx) < 1e-9f ? float.PositiveInfinity : MathF.Abs(1f / dx);
        float tDeltaZ = MathF.Abs(dz) < 1e-9f ? float.PositiveInfinity : MathF.Abs(1f / dz);
        float tMaxX = MathF.Abs(dx) < 1e-9f ? float.PositiveInfinity : (dx > 0 ? (tx + 1 - px) : (px - tx)) * tDeltaX;
        float tMaxZ = MathF.Abs(dz) < 1e-9f ? float.PositiveInfinity : (dz > 0 ? (tz + 1 - pz) : (pz - tz)) * tDeltaZ;

        float travelled = 0f;
        int guard = 0;
        while (travelled <= maxDistance && guard++ < 100_000)
        {
            if (TestTile(world, plane, tx, tz, origin, dir, maxDistance, out hit)) return true;
            if (vertical) return false;
            if (tMaxX < tMaxZ) { tx += stepX; travelled = tMaxX; tMaxX += tDeltaX; }
            else { tz += stepZ; travelled = tMaxZ; tMaxZ += tDeltaZ; }
        }
        return false;
    }

    private static bool TestTile(Cells world, int plane, int tx, int tz, Vector3 origin, Vector3 dir, float maxDistance, out Hit hit)
    {
        hit = default;
        var triangles = new Triangle[MaxTriangles];
        if (!TryDescribe(world, tx, tz, plane, out Cell cell, triangles, includeNoDraw: true)) return false;

        float best = float.PositiveInfinity;
        for (int i = 0; i < cell.TriangleCount; i++)
        {
            Vector3 a = Placed(world, tx, tz, plane, triangles[i].A);
            Vector3 b = Placed(world, tx, tz, plane, triangles[i].B);
            Vector3 c = Placed(world, tx, tz, plane, triangles[i].C);
            if (Intersect(origin, dir, a, b, c, out float t) && t < best) best = t;
        }
        if (float.IsPositiveInfinity(best) || best > maxDistance) return false;
        hit = new(tx, tz, plane, origin + dir * best, best);
        return true;
    }

    private static Vector3 Placed(Cells world, int x, int z, int plane, Point point)
    {
        Position position = LatticePosition(world, x, z, plane, point, 0, 0);
        return new(position.X, position.Y, position.Z);
    }

    private static bool Intersect(Vector3 o, Vector3 d, Vector3 a, Vector3 b, Vector3 c, out float t)
    {
        t = 0f;
        Vector3 e1 = b - a, e2 = c - a;
        Vector3 p = Vector3.Cross(d, e2);
        float det = Vector3.Dot(e1, p);
        if (MathF.Abs(det) < 1e-9f) return false;
        float inv = 1f / det;
        Vector3 s = o - a;
        float u = Vector3.Dot(s, p) * inv;
        if (u < -1e-5f || u > 1f + 1e-5f) return false;
        Vector3 q = Vector3.Cross(s, e1);
        float v = Vector3.Dot(d, q) * inv;
        if (v < -1e-5f || u + v > 1f + 1e-5f) return false;
        t = Vector3.Dot(e2, q) * inv;
        return t >= 0f;
    }

    private static uint[] Covered(uint[] heights, uint[] underlay) => Plane(heights, underlay, Unset(), Unset(), Unset(), Unset());

    /// <summary>The next float toward zero from a positive one.</summary>
    internal static float Before(float value) => BitConverter.UInt32BitsToSingle(Bits(value) - 1);

    internal static float After(float value) => BitConverter.UInt32BitsToSingle(Bits(value) + 1);

    internal static uint[] Ask(Vector3 origin, Vector3 direction, float maxDistance = Reach, int plane = 0) =>
        [Bits(origin.X), Bits(origin.Y), Bits(origin.Z), Bits(direction.X), Bits(direction.Y), Bits(direction.Z), Bits(maxDistance), Word(plane)];

    private static TileCommand Case(uint step, uint[][] worlds, uint[] queries) =>
        TileOracleInput.Ground(step, Payload(RaycastOperation, worlds, queries));
}
