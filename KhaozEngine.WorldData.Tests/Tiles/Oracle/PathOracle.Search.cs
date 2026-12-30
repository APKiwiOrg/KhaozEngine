using System;
using System.Collections.Generic;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

/// <summary>Frozen path search, without the recorded cases.</summary>
internal static partial class PathOracle
{
    internal const int MaxSearchRadius = 4096;

    internal readonly record struct Tile(int X, int Z, int Plane);

    internal readonly record struct Query(Tile Start, int Plane, int AgentSize, int MaxRadius, Tile[] Goals);

    private readonly record struct Goals(Tile[]? List, Tile Single);

    internal readonly record struct Found(Tile[] Tiles, bool Reached, Tile Start)
    {
        internal Tile End => Tiles.Length == 0 ? Start : Tiles[Tiles.Length - 1];
    }

    private readonly record struct Window(int[] Dist, byte[] Parent, Queue<int> Queue, int Side, int Cells,
        int OriginX, int OriginZ, int StartIndex);

    internal readonly record struct Counters(long CellsExpanded, int SearchesRun);

    internal static Found FindPath(MovementOracle.Map map, int plane, Tile start, Tile goal, int agentSize, int maxRadius, out Counters counters)
    {
        counters = default;
        RequireRadius(maxRadius);
        RequireRepresentableWindow(start, maxRadius);
        if (start.X == goal.X && start.Z == goal.Z) return new([], true, new(start.X, start.Z, plane));

        Window window = Open(start, maxRadius);
        int endIndex = Flood(map, plane, agentSize, window, new(null, goal), out _, out counters);
        bool reached = endIndex >= 0;
        if (!reached) endIndex = NearestReachable(window, goal);
        return Rebuild(window, endIndex, reached, start, plane);
    }

    private static int NearestReachable(Window w, Tile goal)
    {
        int best = -1, bestDist = int.MaxValue;
        UInt128 bestSq = UInt128.MaxValue;
        for (int i = 0; i < w.Cells; i++)
        {
            if (w.Dist[i] < 0) continue;
            long ex = (long)w.OriginX + i % w.Side - goal.X;
            long ez = (long)w.OriginZ + i / w.Side - goal.Z;
            ulong ax = (ulong)Math.Abs(ex), az = (ulong)Math.Abs(ez);
            UInt128 sq = (UInt128)ax * ax + (UInt128)az * az;
            if (sq < bestSq || (sq == bestSq && w.Dist[i] < bestDist))
            {
                best = i; bestSq = sq; bestDist = w.Dist[i];
            }
        }
        return best;
    }

    internal static Found FindPathToAny(MovementOracle.Map map, int plane, Tile start, Tile[] goals, int agentSize, int maxRadius,
        out Counters counters, out int goalIndex)
    {
        counters = default;
        goalIndex = -1;
        RequireRadius(maxRadius);
        RequireRepresentableWindow(start, maxRadius);
        var origin = new Tile(start.X, start.Z, plane);
        if (goals.Length == 0) return new([], false, origin);

        Window window = Open(start, maxRadius);
        int endIndex = Flood(map, plane, agentSize, window, new(goals, default), out goalIndex, out counters);
        if (endIndex < 0) return new([], false, origin);
        if (endIndex == window.StartIndex) return new([], true, origin);
        return Rebuild(window, endIndex, true, start, plane);
    }

    internal static void RequireRadius(int maxRadius)
    {
        if (maxRadius < 1 || maxRadius > MaxSearchRadius) throw new ArgumentOutOfRangeException(nameof(maxRadius));
    }

    internal static void RequireRepresentableWindow(Tile start, int maxRadius)
    {
        long x0 = (long)start.X - maxRadius, z0 = (long)start.Z - maxRadius;
        long x1 = (long)start.X + maxRadius + 1, z1 = (long)start.Z + maxRadius + 1;
        if (x0 < int.MinValue || z0 < int.MinValue || x1 > int.MaxValue || z1 > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(start));
    }

    private static Window Open(Tile start, int maxRadius)
    {
        int side = 2 * maxRadius + 1, cells = side * side;
        var dist = new int[cells];
        for (int i = 0; i < cells; i++) dist[i] = -1;
        return new(dist, new byte[cells], new Queue<int>(), side, cells,
            start.X - maxRadius, start.Z - maxRadius, maxRadius * side + maxRadius);
    }

    private static int Flood(MovementOracle.Map map, int plane, int agentSize, Window w, Goals goals, out int goalIndex, out Counters counters)
    {
        goalIndex = -1;
        w.Dist[w.StartIndex] = 0;
        w.Queue.Enqueue(w.StartIndex);

        int[]? goalCells = goals.List is null ? null : GoalCells(goals.List, w);
        int endIndex = -1;
        long expanded = 0;
        while (w.Queue.Count > 0)
        {
            if (goalCells is not null)
            {
                int won = Winner(goalCells, w.Dist);
                if (won >= 0) { goalIndex = won; endIndex = goalCells[won]; break; }
            }

            for (int pass = w.Queue.Count; pass > 0 && endIndex < 0; pass--)
            {
                int cur = w.Queue.Dequeue();
                expanded++;
                int cx = w.OriginX + cur % w.Side, cz = w.OriginZ + cur / w.Side;
                for (byte d = 0; d < 8; d++)
                {
                    MovementOracle.Offset delta = MovementOracle.Delta(d);
                    long nextX = (long)cx + delta.Dx, nextZ = (long)cz + delta.Dz;
                    long windowX = nextX - w.OriginX, windowZ = nextZ - w.OriginZ;
                    if ((ulong)windowX >= (uint)w.Side || (ulong)windowZ >= (uint)w.Side) continue;
                    int nx = (int)nextX, nz = (int)nextZ;
                    int ni = (int)windowZ * w.Side + (int)windowX;
                    if (w.Dist[ni] >= 0) continue;
                    if (!MovementOracle.CanStep(map, cx, cz, plane, d, agentSize)) continue;
                    w.Dist[ni] = w.Dist[cur] + 1;
                    w.Parent[ni] = d;
                    if (goalCells is null && nx == goals.Single.X && nz == goals.Single.Z) { goalIndex = 0; endIndex = ni; break; }
                    w.Queue.Enqueue(ni);
                }
            }
            if (endIndex >= 0) break;
        }

        counters = new(expanded, 1);
        return endIndex;
    }

    private static int[] GoalCells(Tile[] goals, Window w)
    {
        var cells = new int[goals.Length];
        for (int i = 0; i < goals.Length; i++)
        {
            long wx = (long)goals[i].X - w.OriginX, wz = (long)goals[i].Z - w.OriginZ;
            cells[i] = wx < 0 || wx >= w.Side || wz < 0 || wz >= w.Side ? -1 : (int)(wz * w.Side + wx);
        }
        return cells;
    }

    private static int Winner(int[] goalCells, int[] dist)
    {
        int best = -1, bestDist = int.MaxValue;
        for (int i = 0; i < goalCells.Length; i++)
        {
            int cell = goalCells[i];
            if (cell < 0) continue;
            int d = dist[cell];
            if (d < 0 || d >= bestDist) continue;
            best = i;
            bestDist = d;
        }
        return best;
    }

    private static Found Rebuild(Window w, int endIndex, bool reached, Tile start, int plane)
    {
        var origin = new Tile(start.X, start.Z, plane);
        if (endIndex == w.StartIndex) return new([], false, origin);

        var reversed = new Tile[w.Cells];
        int count = 0, idx = endIndex;
        while (idx != w.StartIndex)
        {
            int x = w.OriginX + idx % w.Side, z = w.OriginZ + idx / w.Side;
            reversed[count++] = new(x, z, plane);
            MovementOracle.Offset back = MovementOracle.Delta(w.Parent[idx]);
            idx = (z - back.Dz - w.OriginZ) * w.Side + (x - back.Dx - w.OriginX);
        }
        var tiles = new Tile[count];
        for (int i = 0; i < count; i++) tiles[i] = reversed[count - 1 - i];
        return new(tiles, reached, origin);
    }
}
