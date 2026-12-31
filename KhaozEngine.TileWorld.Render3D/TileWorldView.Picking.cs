using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Render3D;
using KhaozEngine.TileWorld.Render3D;

namespace KhaozEngine.TileWorld;

public sealed partial class TileWorldView
{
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
            _pickInputs.Cut(this), CutArchetypeIds, this, startsInside);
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
            PickScene(plane));
    }

    internal bool IsGameplayObject(TileObject o) => IsGameplayRegion(RegionCoord.Of(o.X, o.Z));

    internal bool IsGameplayRegion(RegionCoord region) =>
        _loaded.TryGetValue(region, out RegionHandles? handles)
        && handles.Residency == TileRegionResidencyState.Gameplay;

    static bool IsFinite(in Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}
