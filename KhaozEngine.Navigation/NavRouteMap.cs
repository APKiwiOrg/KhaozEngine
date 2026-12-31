using System;
using System.Numerics;

namespace KhaozEngine.Navigation;

/// <summary>What a map says about the level of a body on a leg.</summary>
internal enum NavLevelAnswer : byte
{
    No,
    Yes,

    /// <summary>The necessary blocks are missing or no longer match the route.</summary>
    Unknown,
}

/// <summary>What the body that follows a route asks the map it was found on.</summary>
internal abstract class NavRouteMap
{
    internal abstract bool IsSameAs(NavRouteMap other);

    /// <summary>Whether the feet are on the level where the leg to a waypoint ends. The leg to the first one begins
    /// at <paramref name="begin"/>.</summary>
    internal abstract NavLevelAnswer OnLevel(NavPath path, int index, Vector2 begin, Vector3 feet);

    /// <summary>The feet of a body at rest on each waypoint. False when one of them has no height.</summary>
    internal abstract bool TryRest(NavPath path, Span<Vector3> feet);

    /// <summary>Both ends of the drop to a waypoint, or null on a map whose drops nobody can follow yet.</summary>
    internal abstract NavDropTraversal? Drop(NavPath path, int index);
}
