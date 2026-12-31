using System;
using System.Numerics;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.TileWorld;

/// <summary>
/// The walkable object tops a document's objects carry (<see cref="TileObjectArchetype.WalkSurfaces"/>), asked two
/// ways: how high the highest one is over a planar point, and where a ray first lands on one. A bridge deck is the
/// case this exists for: its prop is anchored on the carved bed under it, so the terrain lattice answers the bed and
/// a body, a marker or a click that trusted the lattice alone would sink through the planks.
/// <para>Every surface is placed as <see cref="TileObjectPlacement"/> places the prop, so a deck turned in the editor
/// carries its walkable rect round with it. Edges are inclusive. Quarter turns use exact axes, so a point exactly on a
/// deck edge stays on it under every rotation.</para>
/// <para>The document and the catalogs are READ THROUGH on every call rather than indexed once, for the reason
/// <c>TileDocumentTargets</c> gives in the tile netcode: an edit to either is meant to be visible to the next frame,
/// and a cached index would stand bodies on a deck the world no longer has. The search window is every anchor that
/// could reach the point, measured from the archetypes that HAVE a surface: the farthest rect corner from its mesh
/// origin in tiles, rounded up, plus the largest footprint side and a tile of slack. That bound is a radius, so it
/// holds under any yaw offset as well as the four quarter turns. A catalog with no surfaced archetype answers
/// before a single region is touched.</para>
/// <para>Only LOADED regions are searched, an object whose archetype the catalogs do not define is skipped, and a
/// surface covers every body on its plane under it: something meant to pass beneath a deck belongs on another
/// plane. The archetype is always the AUTHORED one, the same one the model pick and the collision baker read.</para>
/// </summary>
public static class TileWalkSurfaces
{
    /// <summary>
    /// The height of the HIGHEST walk surface covering a planar point, in world metres: the covering object's anchor
    /// height plus <see cref="TileWalkSurface.Height"/>. Allocates nothing, because it runs per drawn body and per
    /// marker outline point per frame.
    /// <para>Terrain is not consulted, so a surface buried under the ground is still reported here. Taking the
    /// higher of the two is the caller's job, and <c>TileDocumentGroundHeight</c> does exactly that.</para>
    /// </summary>
    /// <param name="doc">The world the objects and their anchor heights come from.</param>
    /// <param name="catalogs">The archetypes carrying the surfaces.</param>
    /// <param name="worldX">World x in metres, the space <see cref="TileWorldDocument.HeightAt"/> takes.</param>
    /// <param name="worldZ">World z in metres, negated against tile z through <see cref="TileWorldSpace"/>.</param>
    /// <param name="plane">The plane. Objects on any other plane are ignored, and a plane the document does not
    /// have answers false.</param>
    /// <param name="height">The highest covering surface in world metres, 0 when none covers the point.</param>
    /// <returns>True when at least one surface covers the point.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> or <paramref name="catalogs"/> is null.</exception>
    public static bool TryHeightAt(TileWorldDocument doc, TileWorldCatalogs catalogs, float worldX, float worldZ,
                                   int plane, out float height)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentNullException.ThrowIfNull(catalogs);
        height = 0f;
        if ((uint)plane >= (uint)doc.PlaneCount) return false;
        var view = TileNativeWorld.Of(doc).AcquireQueries(catalogs);
        try
        {
            var result = TileLiveHeightQueries.Sample(view,
                khaoz_tiles_height_kind.KHAOZ_TILES_HEIGHT_WALK, worldX, worldZ, plane);
            height = result.height_metres;
            return result.found != 0;
        }
        finally { view.Return(); }
    }

    /// <summary>
    /// The nearest point where a ray lands on the TOP of a walk surface on one plane, or null. Only a ray travelling
    /// downward can land on a top, so a level or rising ray misses by definition, and a ray that starts under a deck
    /// passes up through it.
    /// </summary>
    /// <param name="doc">The world the objects and their anchor heights come from. Only loaded regions carry
    /// objects.</param>
    /// <param name="catalogs">The archetypes carrying the surfaces.</param>
    /// <param name="plane">The plane picked against. A plane the document does not have misses.</param>
    /// <param name="origin">Ray origin in world metres.</param>
    /// <param name="direction">Ray direction, not necessarily normalised.</param>
    /// <param name="maxDistance">Farthest accepted hit in world metres, inclusive.</param>
    /// <param name="include">Consulted once per object when its nearest hit is reached.</param>
    /// <param name="acceptPoint">Tests eligible hits in distance order until one is accepted.</param>
    /// <returns>The hit, as the same <see cref="TileHit"/> <see cref="TileRaycast"/> answers: the tile is the floor
    /// of the hit point in tile coordinates, and the distance is in world metres.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> or <paramref name="catalogs"/> is null.</exception>
    public static TileHit? Raycast(TileWorldDocument doc, TileWorldCatalogs catalogs, int plane, Vector3 origin,
                                   Vector3 direction, float maxDistance, Func<TileObject, bool>? include = null,
                                   Func<TileObject, Vector3, bool>? acceptPoint = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentNullException.ThrowIfNull(catalogs);
        float lengthSquared = direction.LengthSquared();
        if ((uint)plane >= (uint)doc.PlaneCount || !(maxDistance >= 0f)
            || !(lengthSquared >= 1e-12f) || !float.IsFinite(lengthSquared)
            || !float.IsFinite(origin.X) || !float.IsFinite(origin.Y) || !float.IsFinite(origin.Z)
            || !(direction.Y < 0f))
            return null;
        return TileLiveWalkRay.Pick(doc, catalogs, plane, origin, direction, maxDistance, include, acceptPoint);
    }
}
