using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Primitives;
using KhaozEngine.TileWorld;

namespace KhaozEngine.TileWorld.Render3D;

/// <summary>One object a ray passes through.</summary>
/// <param name="ObjectId">The document object id.</param>
/// <param name="ArchetypeId">Its archetype, so a caller can gate or name the hit without a second document
/// walk.</param>
/// <param name="Distance">First uncut distance inside the box, in units of the direction's length.
/// Without an active cut this is the box entry.</param>
public readonly record struct TileObjectHit(long ObjectId, string ArchetypeId, float Distance);

/// <summary>The applied interior field and the archetypes whose pixels opt into its cut.
/// A default value leaves every object uncut.</summary>
public readonly record struct TileObjectCut(InteriorHeightField? Field, IReadOnlySet<string> ArchetypeIds, InteriorCutFrame Frame = default);

/// <summary>
/// Ray picking against the MODELS of a document's objects: every object whose drawn body the ray passes
/// through, nearest first, so what a player can click IS what they can see, a well's roof included. The
/// counterpart of <see cref="TileRaycast"/>, which answers the GROUND, and of the footprint join, which answers
/// tiles: this one answers the picture.
/// </summary>
/// <remarks>
/// The placement is derived exactly the way a prop draw derives it (<see cref="TileObjectProps.AnchorPosition"/>
/// and <see cref="TileObjectProps.YawRadians"/>, scale 1). The ray turns with the portable sine and cosine of the
/// drawn model, so a distance can differ in its last bits from one that .NET sine and cosine give. On 336 rays through
/// greybox models, 9 of 334 distances differed, by at most two steps of a float, and no hit came, went or moved.
/// The box comes from the <see cref="BoundsSource"/> and is slab-tested in the object's local frame.
/// <para>What this deliberately does NOT decide: whether a hit is clickable. A hidden roof, an out-of-radius
/// prop, or a non-interactive archetype are game and view rules, and the hit carries the archetype id so the
/// caller can apply them. It also does not cut at the ground: a caller that wants "nothing behind the hill"
/// passes the ground hit's distance (plus its own slack) as the max distance.</para>
/// </remarks>
public static class TileObjectRaycast
{
    /// <summary>The local-space model box of an archetype, relative to its anchor. False when the source has
    /// none, which drops its objects from picking rather than inventing a box. A pick asks once for each archetype
    /// near the ray and uses that box for all of its objects. It answers for the document as it was when the pick
    /// began, so what this function edits counts from the next pick on.</summary>
    /// <param name="archetype">The archetype being asked about.</param>
    /// <param name="min">The box minimum, relative to the anchor position.</param>
    /// <param name="max">The box maximum.</param>
    public delegate bool BoundsSource(TileObjectArchetype archetype, out Vector3 min, out Vector3 max);

    /// <summary>Names every object the ray passes through, nearest first, into <paramref name="hits"/>.</summary>
    /// <param name="document">The world the ray is against. Only resident regions carry objects.</param>
    /// <param name="catalogs">The archetypes the document's objects reference. An object whose archetype the
    /// catalog does not know is skipped: there is no model to have clicked.</param>
    /// <param name="plane">The plane picked against.</param>
    /// <param name="origin">Ray origin in world metres.</param>
    /// <param name="direction">Ray direction, not necessarily normalised. Distances come back in units of its
    /// length.</param>
    /// <param name="maxDistance">Hits at or past this are cut, in the same units.</param>
    /// <param name="bounds">The model box per archetype. See <see cref="BoundsSource"/>.</param>
    /// <param name="hits">Cleared first, then filled nearest first. An exact distance tie orders by the LOWER
    /// object id, so a stack of objects answers the same way on every run. The caller is expected to hold one
    /// list and reuse it.</param>
    /// <returns>The number of hits.</returns>
    public static int Pick(TileWorldDocument document, TileWorldCatalogs catalogs, int plane,
        Vector3 origin, Vector3 direction, float maxDistance, BoundsSource bounds, List<TileObjectHit> hits)
        => Pick(document, catalogs, plane, origin, direction, maxDistance, bounds, hits, default);

    /// <summary>Names intersected objects by their first uncut point inside each half-open box segment.
    /// Archetypes outside <paramref name="cut"/> retain the original box entry.</summary>
    public static int Pick(TileWorldDocument document, TileWorldCatalogs catalogs, int plane,
        Vector3 origin, Vector3 direction, float maxDistance, BoundsSource bounds, List<TileObjectHit> hits,
        TileObjectCut cut)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(catalogs);
        ArgumentNullException.ThrowIfNull(bounds);
        ArgumentNullException.ThrowIfNull(hits);
        return TileNativePicker.Objects(document, catalogs, plane, origin, direction, maxDistance, bounds, hits,
            TileNativePicker.Cut.Of(cut.Field, cut.Frame), cut.ArchetypeIds);
    }
}
