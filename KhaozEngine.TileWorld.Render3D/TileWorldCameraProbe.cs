using System;
using System.Numerics;
using KhaozEngine.Render3D;

namespace KhaozEngine.TileWorld.Render3D;

/// <summary>
/// The <see cref="ICameraBoomProbe"/> for a tile world: how far a camera boom reaches from its pivot before it
/// meets the terrain, water and walk surfaces a <see cref="TileWorldView"/> draws, or an object the consumer's
/// filter says blocks the camera.
/// </summary>
/// <remarks>
/// <para>Terrain is <see cref="TileWorldView.PickSurface"/> on the observer's plane, stopped short by the radius.
/// Planes above the observer are not tested for terrain. A surface hit within a millimetre of the pivot is the
/// ground the pivot stands on, which the pick reports for any boom because it counts both faces of the ground. That
/// touching start is skipped by picking once more from a centimetre above the pivot, so a boom rising away from
/// the ground keeps its length. A downward boom stops at the pivot when <c>0.01 / sin(angle)</c> is within the
/// radius, about 2.3 degrees at the default 0.25 m radius. Shallower downward booms can extend, but the eye stays
/// within a centimetre of the surface. A pivot on the ground is handled, but a pivot lifted clear of it with
/// <see cref="FollowCamera3D.PivotHeight"/> is the intended setup and costs one pick instead of two.</para>
/// <para>Objects are <see cref="TileWorldView.PickObjects"/> on the observer's plane and the plane above it, where
/// roofs stand, against every model box grown by the radius on each axis, which gives the boom a sphere's
/// clearance. Hits are walked nearest first and the first that passes survives. A box that already contains the
/// origin is skipped, so a subject pressed against a wall does not collapse its own boom. An archetype the filter
/// rejects never stops the boom, and neither does a roof <see cref="TileWorldView.IsRoofHidden"/> reports hidden,
/// because an invisible ceiling must never stop a camera.</para>
/// <para>The authored archetype decides, as in object picking, not a look override. Keeps its arrays, so a warmed
/// call allocates no managed memory. Only a call from inside the bounds source or the filter makes arrays of its own.
/// Not thread-safe, like the view it reads.</para>
/// </remarks>
public sealed class TileWorldCameraProbe : ICameraBoomProbe
{
    readonly TileWorldView _view;
    readonly TileObjectRaycast.BoundsSource _bounds;
    readonly Func<TileObjectArchetype, bool> _blocks;
    TileCameraPick? _kept;

    /// <summary>A probe over one view.</summary>
    /// <param name="view">The view whose drawn surfaces, observer and roof rule the boom is tested against.</param>
    /// <param name="bounds">The model box per archetype, normally <see cref="TileObjectBoundsCache.TryGetBounds"/>
    /// over the resolver the view draws with.</param>
    /// <param name="blocks">Which archetypes stop the camera. Tags are game content, so the engine names none. What
    /// this function or <paramref name="bounds"/> edits counts from the next call of <see cref="Reach"/> on.</param>
    public TileWorldCameraProbe(TileWorldView view, TileObjectRaycast.BoundsSource bounds,
                                Func<TileObjectArchetype, bool> blocks)
    {
        _view = view ?? throw new ArgumentNullException(nameof(view));
        _bounds = bounds ?? throw new ArgumentNullException(nameof(bounds));
        _blocks = blocks ?? throw new ArgumentNullException(nameof(blocks));
        _kept = new TileCameraPick(view, bounds, blocks);
    }

    /// <inheritdoc />
    public float Reach(Vector3 origin, Vector3 direction, float length, float radius)
    {
        // A call from inside the bounds source or the filter finds none kept and gets one of its own.
        TileCameraPick pick = _kept ?? new TileCameraPick(_view, _bounds, _blocks);
        _kept = null;
        try { return pick.Reach(origin, direction, length, radius); }
        finally { _kept = pick; }
    }
}
