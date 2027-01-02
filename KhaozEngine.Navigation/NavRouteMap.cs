using System;
using System.Numerics;

namespace KhaozEngine.Navigation;

/// <summary>What a map says about a body on a route.</summary>
internal enum NavRouteAnswer : byte
{
    No,
    Yes,

    /// <summary>A block is missing, or the map changed around the question.</summary>
    Unknown,

    /// <summary>Nothing under the feet tells the level. In the middle of a waypoint something does,
    /// for feet less than about half the body's height off the height at rest.</summary>
    Unsure,
}

/// <summary>What the body that follows a route asks the map it was found on.</summary>
internal abstract class NavRouteMap
{
    internal abstract bool IsSameAs(NavRouteMap other);

    /// <summary>Names the map as it is now, for <see cref="IsStill"/>.</summary>
    internal virtual long Revision => 0;

    /// <summary>Whether no change ran since a revision was read.</summary>
    internal virtual bool IsStill(long revision) => true;

    /// <summary>Whether the feet are on the level where the leg to a waypoint ends. The leg to the first one begins
    /// at <paramref name="begin"/>.</summary>
    internal abstract NavRouteAnswer OnLevel(NavPath path, int index, Vector2 begin, Vector3 feet);

    /// <summary>Fills the feet of a body at rest on each waypoint from one on. No when one of them has no height.</summary>
    internal abstract NavRouteAnswer FindRest(NavPath path, Span<Vector3> feet, int first = 0);

    /// <summary>The drop to a waypoint. No where nobody can follow it, and Unknown while the map cannot say.</summary>
    internal abstract NavRouteAnswer Drop(NavPath path, int index, out NavRouteDrop drop);
}
