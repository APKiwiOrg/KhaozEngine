using System;
using System.Collections.Generic;
using Tile = KhaozEngine.Tests.WorldData.Tiles.Oracle.PathOracle.Tile;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

/// <summary>Frozen TileReach and TileInteractionReach over the frozen collision map. Policy zero is TileReach.</summary>
internal static class ReachOracle
{
    internal const byte Diagonals = 1, Overlap = 2;
    private const byte W = 0, E = 1, S = 2, N = 3, SW = 4, SE = 5, NW = 6, NE = 7;

    internal readonly struct Footprint
    {
        internal readonly int X, Z, Width, Height;

        internal Footprint(int x, int z, int width, int height)
        {
            X = x;
            Z = z;
            Width = width;
            Height = height;
        }

        internal bool IsEmpty => Width <= 0 || Height <= 0;
        internal int X1 => Edge(X, Width);
        internal int Z1 => Edge(Z, Height);

        internal bool Contains(int x, int z)
        {
            int x1 = X1, z1 = Z1;
            return x >= X && x < x1 && z >= Z && z < z1;
        }

        private static int Edge(int origin, int size)
        {
            long edge = (long)origin + size;
            if (edge < int.MinValue || edge > int.MaxValue) throw new InvalidOperationException();
            return (int)edge;
        }
    }

    internal static List<Tile> Set(MovementOracle.Map map, Footprint footprint, int plane, int agentSize, byte policy)
    {
        if (agentSize < 1) throw new ArgumentOutOfRangeException(nameof(agentSize));
        return (policy & (Diagonals | Overlap)) == 0
            ? Anchors(map, footprint, plane, agentSize)
            : PolicyAnchors(map, footprint, plane, agentSize, policy);
    }

    internal static bool Contains(MovementOracle.Map map, Footprint footprint, int plane, Tile from, int agentSize, byte policy)
    {
        if (agentSize < 1) throw new ArgumentOutOfRangeException(nameof(agentSize));
        if ((policy & (Diagonals | Overlap)) != 0)
        {
            if (from.Plane != plane) return false;
            return Holds(PolicyAnchors(map, footprint, plane, agentSize, policy), from);
        }

        if (agentSize == 1) return from.Plane == plane && Holds(Cardinal(map, footprint, plane), from);
        if (from.Plane != plane || Overlaps(from, agentSize, footprint)) return false;
        List<Tile> set = Cardinal(map, footprint, plane);
        for (int i = 0; i < set.Count; i++)
        {
            Tile c = set[i];
            if ((long)c.X >= from.X && (long)c.X < (long)from.X + agentSize
                && (long)c.Z >= from.Z && (long)c.Z < (long)from.Z + agentSize) return true;
        }
        return false;
    }

    internal static bool TryNearest(MovementOracle.Map map, Footprint footprint, int plane, Tile from, int agentSize,
        int maxRadius, byte policy, out Tile reachTile, out PathOracle.Found path, out PathOracle.Counters counters)
    {
        if (agentSize < 1) throw new ArgumentOutOfRangeException(nameof(agentSize));
        if (maxRadius < 1 || maxRadius > PathOracle.MaxSearchRadius) throw new ArgumentOutOfRangeException(nameof(maxRadius));
        reachTile = default;
        path = new([], true, from);
        counters = default;
        if (from.Plane != plane || footprint.IsEmpty) return false;
        if (Distance(footprint, from) > (long)maxRadius + agentSize) return false;

        List<Tile> candidates = Set(map, footprint, plane, agentSize, policy);
        if (candidates.Count == 0) return false;
        var goals = new Tile[candidates.Count];
        for (int i = 0; i < goals.Length; i++) goals[i] = candidates[i];
        PathOracle.Found found = PathOracle.FindPathToAny(map, plane, from, goals, agentSize, maxRadius, out counters, out int index);
        if (!found.Reached) return false;
        reachTile = candidates[index];
        path = found;
        return true;
    }

    internal static long Distance(Footprint footprint, Tile from)
    {
        long dx = Math.Max(Math.Max((long)footprint.X - from.X, (long)from.X - ((long)footprint.X + footprint.Width - 1)), 0L);
        long dz = Math.Max(Math.Max((long)footprint.Z - from.Z, (long)from.Z - ((long)footprint.Z + footprint.Height - 1)), 0L);
        return Math.Max(dx, dz);
    }

    /// <summary>The cardinal reach tiles, footprint tiles by Z then X, each offering W, E, S, N.</summary>
    private static List<Tile> Cardinal(MovementOracle.Map map, Footprint footprint, int plane)
    {
        var found = new List<Tile>();
        if (footprint.IsEmpty) return found;
        for (int z = footprint.Z; z < footprint.Z1; z++)
            for (int x = footprint.X; x < footprint.X1; x++)
                for (byte outward = W; outward <= N; outward++)
                {
                    MovementOracle.Offset delta = MovementOracle.Delta(outward);
                    long nextX = (long)x + delta.Dx, nextZ = (long)z + delta.Dz;
                    if (nextX < int.MinValue || nextX > int.MaxValue || nextZ < int.MinValue || nextZ > int.MaxValue) continue;
                    int nx = (int)nextX, nz = (int)nextZ;
                    if (footprint.Contains(nx, nz)) continue;
                    if (!MovementOracle.CanStep(map, x, z, plane, outward, 1)) continue;
                    found.Add(new Tile(nx, nz, plane));
                }
        return found;
    }

    /// <summary>Anchors of a larger agent for TileReach. Anchors past the range of an int are left out.</summary>
    private static List<Tile> Anchors(MovementOracle.Map map, Footprint footprint, int plane, int agentSize)
    {
        List<Tile> reach = Cardinal(map, footprint, plane);
        if (agentSize == 1) return reach;
        var anchors = new List<Tile>();
        var seen = new HashSet<Tile>();
        for (int i = 0; i < reach.Count; i++)
            for (int dz = 0; dz < agentSize; dz++)
                for (int dx = 0; dx < agentSize; dx++)
                {
                    long anchorX = (long)reach[i].X - dx, anchorZ = (long)reach[i].Z - dz;
                    if (anchorX < int.MinValue || anchorX > int.MaxValue || anchorZ < int.MinValue || anchorZ > int.MaxValue) continue;
                    var anchor = new Tile((int)anchorX, (int)anchorZ, plane);
                    if (Overlaps(anchor, agentSize, footprint) || !seen.Add(anchor)) continue;
                    anchors.Add(anchor);
                }
        return anchors;
    }

    /// <summary>Anchors for TileInteractionReach with a policy. Offsets wrap, and a larger agent has to stand.</summary>
    private static List<Tile> PolicyAnchors(MovementOracle.Map map, Footprint footprint, int plane, int agentSize, byte policy)
    {
        List<Tile> oneTile = PolicyTiles(map, footprint, plane, policy);
        if (agentSize == 1) return oneTile;
        var anchors = new List<Tile>();
        var seen = new HashSet<Tile>();
        for (int i = 0; i < oneTile.Count; i++)
            for (int dz = 0; dz < agentSize; dz++)
                for (int dx = 0; dx < agentSize; dx++)
                {
                    var anchor = new Tile(oneTile[i].X - dx, oneTile[i].Z - dz, plane);
                    if (Overlaps(anchor, agentSize, footprint) && (policy & Overlap) == 0) continue;
                    if (!MovementOracle.CanStand(map, anchor.X, anchor.Z, plane, agentSize)) continue;
                    if (seen.Add(anchor)) anchors.Add(anchor);
                }
        return anchors;
    }

    private static List<Tile> PolicyTiles(MovementOracle.Map map, Footprint footprint, int plane, byte policy)
    {
        List<Tile> found = Cardinal(map, footprint, plane);
        if (footprint.IsEmpty) return found;
        if ((policy & Diagonals) != 0)
            for (byte corner = SW; corner <= NE; corner++)
            {
                int sx = corner is SW or NW ? -1 : 1, sz = corner is SW or SE ? -1 : 1;
                int x = sx < 0 ? footprint.X : footprint.X1 - 1;
                int z = sz < 0 ? footprint.Z : footprint.Z1 - 1;
                if (!MovementOracle.CanStep(map, x, z, plane, corner, 1)) continue;
                found.Add(new Tile(x + sx, z + sz, plane));
            }
        if ((policy & Overlap) != 0)
            for (int z = footprint.Z; z < footprint.Z1; z++)
                for (int x = footprint.X; x < footprint.X1; x++)
                    if (MovementOracle.CanStand(map, x, z, plane, 1)) found.Add(new Tile(x, z, plane));
        return found;
    }

    private static bool Holds(List<Tile> set, Tile from)
    {
        for (int i = 0; i < set.Count; i++)
            if (set[i].X == from.X && set[i].Z == from.Z && set[i].Plane == from.Plane) return true;
        return false;
    }

    private static bool Overlaps(Tile anchor, int size, Footprint r) =>
        (long)anchor.X < (long)r.X + r.Width && (long)anchor.X + size > r.X
        && (long)anchor.Z < (long)r.Z + r.Height && (long)anchor.Z + size > r.Z;
}
