using System;
using System.Numerics;

namespace KhaozEngine.TileWorld;

/// <summary>A ray hit on the ground lattice.</summary>
public readonly record struct TileHit(int X, int Z, int Plane, Vector3 Point, float Distance);

/// <summary>Ray against the tile lattice, GPU-free, so the editor's click and the game's click-to-walk share
/// it. World units are tiles times <see cref="TileWorldDocument.TileSize"/> on x/z and metres on y, with world z
/// running opposite to tile z through <see cref="TileWorldSpace"/>.</summary>
public static class TileRaycast
{
    /// <summary>The first ground hit along the ray on this plane, or null when it crosses no solid tile.
    /// <paramref name="direction"/> need not be normalised, and the reported distance is in world units.</summary>
    public static TileHit? Pick(TileWorldDocument doc, int plane, Vector3 origin, Vector3 direction, float maxDistance = 2000f)
    {
        ArgumentNullException.ThrowIfNull(doc);
        return TileLiveHeightQueries.GroundRay(doc, plane, origin, direction, maxDistance);
    }
}
