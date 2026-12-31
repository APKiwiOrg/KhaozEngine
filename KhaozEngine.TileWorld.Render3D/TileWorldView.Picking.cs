using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.TileWorld.Render3D;

namespace KhaozEngine.TileWorld;

public sealed partial class TileWorldView
{
    Func<TileObject, Vector3, bool>? _walkSurfacePointFilter;

    // The document and catalogs this view reads, for the camera probe that resolves object hits and roof rules
    // against the same world the view draws.
    internal TileWorldDocument Document => _doc;
    internal TileWorldCatalogs Catalogs => _catalogs;

    /// <summary>Names the full authored objects intersected by a ray inside Gameplay regions. Decor HLOD is a
    /// render representation only and never contributes a target. The bounds source remains the full resolved
    /// object mesh, so entering Gameplay changes eligibility rather than click shape. Opted-in archetypes
    /// report their first uncut point against the field currently published to the scene.</summary>
    public int PickObjects(int plane, Vector3 origin, Vector3 direction, float maxDistance,
                           TileObjectRaycast.BoundsSource bounds, List<TileObjectHit> hits)
        => PickObjectsWithContainment(plane, origin, direction, maxDistance, bounds, hits, null);

    internal int PickObjectsWithContainment(int plane, Vector3 origin, Vector3 direction, float maxDistance,
                                            TileObjectRaycast.BoundsSource bounds, List<TileObjectHit> hits,
                                            HashSet<long>? startsInside)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(bounds);
        ArgumentNullException.ThrowIfNull(hits);
        return TileNativePicker.Objects(_doc, _catalogs, plane, origin, direction, maxDistance, bounds, hits,
            PickScene(plane, withWater: false), null, startsInside);
    }

    internal int LegacyPickObjects(int plane, Vector3 origin, Vector3 direction, float maxDistance,
                                   TileObjectRaycast.BoundsSource bounds, List<TileObjectHit> hits)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        // Picks keep the archetype-set route. Relevance only removes render flags from instances whose
        // drawn bounds cannot overlap an interior, so their existing pick result is unchanged.
        int count = TileObjectRaycast.LegacyPick(_doc, _catalogs, plane, origin, direction, maxDistance, bounds, hits,
            new TileObjectCut(AppliedInteriorCut, CutArchetypeIds, _scene.InteriorCutFrame));
        int kept = 0;
        for (int i = 0; i < count; i++)
        {
            TileObjectHit hit = hits[i];
            if (_doc.FindObject(hit.ObjectId) is not { } o ||
                !_loaded.TryGetValue(RegionCoord.Of(o.X, o.Z), out RegionHandles? handles) ||
                handles.Residency != TileRegionResidencyState.Gameplay)
                continue;
            hits[kept++] = hit;
        }
        if (kept < hits.Count) hits.RemoveRange(kept, hits.Count - kept);
        return kept;
    }

    /// <summary>The nearest visible ground, water or walkable object top on one plane, or null when the ray misses.
    /// <para>The ground candidate is the authored terrain from <see cref="TileRaycast"/>, limited to drawable
    /// tiles in regions this view holds at <see cref="TileRegionResidencyState.Gameplay"/> residency. Water
    /// candidates are the exact cached <see cref="WaterPlane"/> rectangles this view draws for those Gameplay
    /// regions. Like the draw path, picking reuses that cache until the
    /// affected mesh is rebuilt or its water look changes, matching the surface the next draw will submit.</para>
    /// <para>The third candidate is the <see cref="TileObjectArchetype.WalkSurfaces"/> of objects anchored in those
    /// same Gameplay regions, the rule <see cref="PickObjects"/> uses, through <see cref="TileWalkSurfaces.Raycast"/>.
    /// So a ray aimed at a bridge deck names the tile under the point on the planks rather than the carved bed below
    /// them. The surface reads the document live, like the model pick, and the archetype is the authored one rather
    /// than an override.</para>
    /// <para><paramref name="direction"/> need not be normalised. The reported distance and
    /// <paramref name="maxDistance"/> are in world metres. Nearest wins. Authored terrain wins an exact distance
    /// tie with water, because it depth-occludes a water plane at the same point, and a walk surface wins an exact
    /// tie with either, because the prop carrying it draws on top.</para></summary>
    /// <param name="plane">The document plane to pick.</param>
    /// <param name="origin">Ray origin in world metres.</param>
    /// <param name="direction">Ray direction, not necessarily normalised.</param>
    /// <param name="maxDistance">Farthest accepted hit in world metres, inclusive.</param>
    public TileHit? PickSurface(int plane, Vector3 origin, Vector3 direction, float maxDistance = 2000f)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        float lengthSquared = direction.LengthSquared();
        if (plane < 0 || plane >= _planes || !(maxDistance >= 0f)
            || !(lengthSquared >= 1e-12f) || !float.IsFinite(lengthSquared)
            || !IsFinite(origin)) return null;

        return TileNativePicker.Surface(_doc, _catalogs, plane, origin, direction, maxDistance,
            PickScene(plane, withWater: true));
    }

    internal TileHit? LegacyPickSurface(int plane, Vector3 origin, Vector3 direction, float maxDistance = 2000f)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        float lengthSquared = direction.LengthSquared();
        if (plane < 0 || plane >= _planes || !(maxDistance >= 0f)
            || !(lengthSquared >= 1e-12f) || !float.IsFinite(lengthSquared)
            || !IsFinite(origin))
            return null;

        Vector3 ray = Vector3.Normalize(direction);
        TileHit? terrain = TileRaycast.Pick(_doc, plane, origin, ray, maxDistance, _terrainPickFilter);
        TileHit? water = null;
        foreach (KeyValuePair<RegionCoord, RegionHandles> entry in _loaded)
        {
            if (entry.Value.Residency != TileRegionResidencyState.Gameplay) continue;
            IReadOnlyList<WaterPlane> planes = PreparedWaterOf(entry.Key, plane);
            for (int i = 0; i < planes.Count; i++)
            {
                WaterPlane candidatePlane = planes[i];
                if (!IntersectWaterPlane(candidatePlane, origin, ray, maxDistance, out float distance)) continue;

                Vector3 point = origin + ray * distance;
                TileHit candidate = CreateWaterHit(candidatePlane, plane, point, distance);
                if (water is null || IsNearerWater(candidate, water.Value)) water = candidate;
            }
        }

        TileHit? nearest = water is { } nearestWater
            && (terrain is null || nearestWater.Distance < terrain.Value.Distance)
            ? nearestWater
            : terrain;
        TileHit? surface = TileWalkSurfaces.LegacyRaycast(_doc, _catalogs, plane, origin, ray, maxDistance,
            _walkSurfacePickFilter, _walkSurfacePointFilter ??= AcceptWalkSurfacePoint);
        return surface is { } deck && (nearest is null || deck.Distance <= nearest.Value.Distance)
            ? deck
            : nearest;
    }

    internal bool IsGameplayObject(TileObject o) =>
        _loaded.TryGetValue(RegionCoord.Of(o.X, o.Z), out RegionHandles? handles)
        && handles.Residency == TileRegionResidencyState.Gameplay;

    bool AcceptWalkSurfacePoint(TileObject o, Vector3 point) =>
        AppliedInteriorCut is not { } field || !CutArchetypeIds.Contains(o.ArchetypeId) || !field.Contains(point, _scene.InteriorCutFrame);

    bool IsRenderedTerrain(int x, int z, int plane) =>
        _loaded.TryGetValue(RegionCoord.Of(x, z), out RegionHandles? handles)
        && handles.Residency == TileRegionResidencyState.Gameplay
        && handles.Meshes[plane] is not null
        && TileGroundTriangles.IsDrawable(_doc, x, z, plane);

    static bool IsFinite(in Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    static bool IntersectWaterPlane(in WaterPlane plane, Vector3 origin, Vector3 direction, float maxDistance,
                                    out float distance)
    {
        distance = 0f;
        if (direction.Y == 0f) return false;

        var min = new Vector3(
            plane.CenterX - plane.HalfExtentX,
            plane.SurfaceY,
            plane.CenterZ - plane.HalfExtentZ);
        var max = new Vector3(
            plane.CenterX + plane.HalfExtentX,
            plane.SurfaceY,
            plane.CenterZ + plane.HalfExtentZ);
        return RayMath.IntersectAabb(origin, direction, min, max, out distance)
            && distance <= maxDistance;
    }

    TileHit CreateWaterHit(in WaterPlane plane, int documentPlane, Vector3 point, float distance)
    {
        float tileSize = _doc.TileSize;
        int minX = TileEdge(plane.CenterX - plane.HalfExtentX, tileSize, z: false);
        int maxX = TileEdge(plane.CenterX + plane.HalfExtentX, tileSize, z: false) - 1;
        int minZ = TileEdge(plane.CenterZ + plane.HalfExtentZ, tileSize, z: true);
        int maxZ = TileEdge(plane.CenterZ - plane.HalfExtentZ, tileSize, z: true) - 1;
        int x = Math.Clamp((int)MathF.Floor(TileWorldSpace.TileX(point.X, tileSize)), minX, maxX);
        int z = Math.Clamp((int)MathF.Floor(TileWorldSpace.TileZ(point.Z, tileSize)), minZ, maxZ);
        return new TileHit(x, z, documentPlane, point, distance);
    }

    // Water planes come from TileWaterPlanes.ToPlane, whose edges are exact tile lattice edges before their
    // float world transform. Rounding is the inverse that recovers those integer edges without letting a tiny
    // multiply or divide error move an outer-edge hit into the neighbouring tile.
    static int TileEdge(float world, float tileSize, bool z) =>
        (int)MathF.Round(z ? TileWorldSpace.TileZ(world, tileSize) : TileWorldSpace.TileX(world, tileSize));

    static bool IsNearerWater(in TileHit candidate, in TileHit current) =>
        candidate.Distance < current.Distance
        || (candidate.Distance == current.Distance
            && (candidate.X < current.X || (candidate.X == current.X && candidate.Z < current.Z)));
}
