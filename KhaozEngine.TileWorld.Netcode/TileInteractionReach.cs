using System;
using System.Collections.Generic;
using KhaozEngine.TileWorld;

namespace KhaozEngine.TileWorld.Netcode;

/// <summary>Policy-aware interaction reach built on the default <see cref="TileReach"/> contract.</summary>
public static class TileInteractionReach
{
    /// <summary>Every interaction anchor admitted by <paramref name="policy"/>, in deterministic order.</summary>
    public static IReadOnlyList<TileCoord> Set(TileCollisionMap map, TileRect footprint, int plane, int agentSize,
        TileInteractionReachPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentOutOfRangeException.ThrowIfLessThan(agentSize, 1);
        return TileLiveReach.Anchors(map, footprint, plane, agentSize, (byte)policy);
    }

    /// <summary>Whether an actor anchor is admitted by the interaction reach policy.</summary>
    public static bool Contains(TileCollisionMap map, TileRect footprint, int plane, TileCoord from, int agentSize,
        TileInteractionReachPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentOutOfRangeException.ThrowIfLessThan(agentSize, 1);
        return TileLiveReach.Contains(map, footprint, plane, from, agentSize, (byte)policy);
    }

    /// <summary>Finds the nearest reachable interaction anchor admitted by the policy.</summary>
    public static bool TryNearest(TileCollisionMap map, TileRect footprint, int plane, TileCoord from,
        int agentSize, int maxRadius, TileInteractionReachPolicy policy, out TileCoord reachTile,
        out TilePath path, TilePathfinderScratch? scratch = null)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentOutOfRangeException.ThrowIfLessThan(agentSize, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxRadius, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxRadius, TilePathfinder.MaxSearchRadius);
        return TileLiveReach.TryNearest(map, footprint, plane, from, agentSize, maxRadius, (byte)policy, scratch,
            out reachTile, out path);
    }

    /// <summary>The deterministic eight-way facing from an admitted anchor toward the target.</summary>
    public static TileDirection FacingToward(TileCollisionMap map, TileRect footprint, int plane, TileCoord from,
        int agentSize, TileInteractionReachPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentOutOfRangeException.ThrowIfLessThan(agentSize, 1);
        if (!Has(policy, TileInteractionReachPolicy.IncludeDiagonals)
            && !Has(policy, TileInteractionReachPolicy.IncludeOverlap))
            return TileReach.FacingToward(map, footprint, plane, from, agentSize);
        if (footprint.IsEmpty || from.Plane != plane) return TileDirection.W;

        long x0 = from.X, x1 = x0 + agentSize, z0 = from.Z, z1 = z0 + agentSize;
        long fx0 = footprint.X, fx1 = fx0 + footprint.Width;
        long fz0 = footprint.Z, fz1 = fz0 + footprint.Height;
        bool zOverlap = z0 < fz1 && z1 > fz0;
        bool xOverlap = x0 < fx1 && x1 > fx0;
        if (zOverlap && x0 == fx1) return TileDirection.W;
        if (zOverlap && x1 == fx0) return TileDirection.E;
        if (xOverlap && z0 == fz1) return TileDirection.S;
        if (xOverlap && z1 == fz0) return TileDirection.N;
        if (x1 == fx0 && z1 == fz0) return TileDirection.NE;
        if (x0 == fx1 && z1 == fz0) return TileDirection.NW;
        if (x1 == fx0 && z0 == fz1) return TileDirection.SE;
        if (x0 == fx1 && z0 == fz1) return TileDirection.SW;

        long dx = ((2L * footprint.X) + footprint.Width - 1) - ((2L * from.X) + agentSize - 1);
        long dz = ((2L * footprint.Z) + footprint.Height - 1) - ((2L * from.Z) + agentSize - 1);
        return Direction(Math.Sign(dx), Math.Sign(dz));
    }

    static bool Has(TileInteractionReachPolicy policy, TileInteractionReachPolicy value) =>
        (policy & value) != 0;

    static TileDirection Direction(int dx, int dz) => (dx, dz) switch
    {
        (-1, -1) => TileDirection.SW,
        (1, -1) => TileDirection.SE,
        (-1, 1) => TileDirection.NW,
        (1, 1) => TileDirection.NE,
        (-1, 0) => TileDirection.W,
        (1, 0) => TileDirection.E,
        (0, -1) => TileDirection.S,
        (0, 1) => TileDirection.N,
        _ => TileDirection.W,
    };
}
