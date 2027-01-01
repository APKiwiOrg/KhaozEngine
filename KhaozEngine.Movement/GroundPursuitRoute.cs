using System;
using System.Numerics;
using KhaozEngine.Navigation;

namespace KhaozEngine.Movement;

/// <summary>A validated walk corridor and its horizontal progress, independent of physics stepping.</summary>
internal sealed class GroundPursuitRoute
{
    private readonly Vector3[] _feet;
    private readonly NavPath _path;
    private readonly NavRouteMap _map;
    private readonly Vector3 _origin;
    private Vector3 _legOrigin;
    private int _index;

    private GroundPursuitRoute(NavPath path, NavRouteMap map, Vector3 origin, Vector3[] feet)
    {
        _path = path;
        _map = map;
        _origin = origin;
        _legOrigin = origin;
        _feet = feet;
    }

    /// <summary>Whether the map still has the blocks that the route was found on.</summary>
    internal bool IsCurrent => _path.IsCurrent;

    internal void LetGo() => _path.LetGo();

    internal Vector3 Endpoint => _feet[^1];
    internal Vector3 Active => _feet[_index];

    internal static GroundPursuitDetail Validate(NavPath path, NavRouteMap map, NavGoalRegion goal,
        Vector3 start, Func<Vector3, Vector3, bool> allowsSegment, out GroundPursuitRoute? route)
    {
        route = null;
        if (ReferenceEquals(path, NavPath.NotLoaded)) return GroundPursuitDetail.MapNotLoaded;
        if (!path.IsCurrent) return GroundPursuitDetail.MapChanged;
        if (path.Status == NavPathStatus.Partial) return GroundPursuitDetail.PartialRoute;
        if (path.Status != NavPathStatus.Complete) return GroundPursuitDetail.UnreachableRoute;
        if (path.Waypoints.Count == 0) return GroundPursuitDetail.EmptyRoute;
        var feet = new Vector3[path.Waypoints.Count];
        int walked = 0;
        while (walked < feet.Length && path.Waypoints[walked].Kind == NavWaypointKind.Walk) walked++;
        NavRouteAnswer rests = map.FindRest(path, feet.AsSpan(0, walked));
        if (rests != NavRouteAnswer.Yes) return Refusal(rests, GroundPursuitDetail.InvalidEndpoint);
        if (walked < feet.Length) return GroundPursuitDetail.NonWalkRoute;
        if (!goal.Contains(feet[^1])) return GroundPursuitDetail.InvalidEndpoint;
        // Validate the physical start and each kept segment, including shortcuts made by the straightener.
        Vector3 from = start;
        foreach (Vector3 to in feet)
        {
            NavRouteAnswer walks = Walks(path, allowsSegment, from, to);
            if (walks != NavRouteAnswer.Yes) return Refusal(walks, GroundPursuitDetail.InvalidEntry);
            from = to;
        }
        route = new(path, map, start, feet);
        return GroundPursuitDetail.None;
    }

    private static GroundPursuitDetail Refusal(NavRouteAnswer answer, GroundPursuitDetail detail)
        => answer == NavRouteAnswer.Unknown ? GroundPursuitDetail.MapChanged : detail;

    private static NavRouteAnswer Walks(NavPath path, Func<Vector3, Vector3, bool> allowsSegment, Vector3 from, Vector3 to)
    {
        var question = new WalkQuestion(allowsSegment, from, to);
        if (!path.TryAsk(ref question)) return NavRouteAnswer.Unknown;
        return question.Allowed ? NavRouteAnswer.Yes : NavRouteAnswer.No;
    }

    /// <summary>Whether the map of the route refuses the way to the active waypoint.</summary>
    internal bool RefusesActive(Vector3 position, Func<Vector3, Vector3, bool> allowsSegment)
        => Walks(_path, allowsSegment, position, Active) == NavRouteAnswer.No;

    // A crossed waypoint may enter the next layer through segment admission. A third layer is off-route.
    // Without crossing, proximity only advances on the active layer and a refused shortcut still permits approach.
    // Farther away the layer decides nothing, so it is asked only near the waypoint or past it.
    // A pursuit cannot stop on a waypoint, so where nothing tells the layer the admission alone decides.
    internal bool Advance(Vector3 position, float radius, Func<Vector3, Vector3, bool> allowsSegment)
    {
        while (_index < _feet.Length - 1)
        {
            bool passed = PassedActive(position, radius);
            if (!passed && Distance(position, Active) > radius) break;
            NavRouteAnswer active = OnLevel(_index, position);
            if (active != NavRouteAnswer.Yes)
            {
                if (!passed) break;
                NavRouteAnswer next = OnLevel(_index + 1, position);
                if (next == NavRouteAnswer.No && active == NavRouteAnswer.No) return false;
                bool unknown = active == NavRouteAnswer.Unknown || next == NavRouteAnswer.Unknown;
                if (unknown && next != NavRouteAnswer.Yes) break;
            }
            NavRouteAnswer walks = Walks(_path, allowsSegment, position, _feet[_index + 1]);
            if (walks == NavRouteAnswer.No) return !passed;
            if (walks != NavRouteAnswer.Yes) break;
            _index++;
            _legOrigin = position;
        }
        return true;
    }

    private bool PassedActive(Vector3 position, float radius)
    {
        // Crossing follows the actual steering leg. Proximity skipping a waypoint does not visit it.
        Vector3 from = _legOrigin;
        double dx = (double)Active.X - from.X, dz = (double)Active.Z - from.Z;
        double squared = dx * dx + dz * dz;
        double px = (double)position.X - Active.X, pz = (double)position.Z - Active.Z;
        if (squared == 0 || px * dx + pz * dz < 0) return false;
        double lateral = Math.Abs(px * dz - pz * dx) / Math.Sqrt(squared);
        // Match the follower's float-step slack so an on-line controller step survives world-coordinate rounding.
        float magnitude = MathF.Max(MaxAbsXz(from), MathF.Max(MaxAbsXz(Active), MaxAbsXz(position)));
        double ulp = magnitude == float.MaxValue ? (double)magnitude - FloatUlp.Down(magnitude)
            : (double)FloatUlp.Up(magnitude) - magnitude;
        return lateral <= radius + 4 * ulp;
    }

    private static float MaxAbsXz(Vector3 position) => MathF.Max(MathF.Abs(position.X), MathF.Abs(position.Z));

    internal bool AtTerminal(Vector3 position, float radius)
        => _index == _feet.Length - 1 && Distance(position, Endpoint) <= radius
            && OnLevel(_index, position) == NavRouteAnswer.Yes;

    private NavRouteAnswer OnLevel(int index, Vector3 position)
        => _map.OnLevel(_path, index, new(_origin.X, _origin.Z), position);

    internal double CorridorDistance(Vector3 position)
    {
        Vector3 from = _index == 0 ? _origin : _feet[_index - 1];
        double dx = (double)Active.X - from.X, dz = (double)Active.Z - from.Z;
        double squared = dx * dx + dz * dz;
        double t = squared == 0 ? 0 : Math.Clamp((((double)position.X - from.X) * dx +
            ((double)position.Z - from.Z) * dz) / squared, 0, 1);
        double x = position.X - (from.X + t * dx), z = position.Z - (from.Z + t * dz);
        return Math.Sqrt(x * x + z * z);
    }

    internal double Remaining(Vector3 position)
    {
        double length = Distance(position, Active);
        for (int i = _index + 1; i < _feet.Length; i++) length += Distance(_feet[i - 1], _feet[i]);
        return length;
    }

    internal bool TryDirection(Vector3 position, out Vector2 direction)
    {
        double dx = (double)Active.X - position.X, dz = (double)Active.Z - position.Z;
        double length = Math.Sqrt(dx * dx + dz * dz);
        direction = length == 0 ? default : new((float)(dx / length), (float)(dz / length));
        return length > 0;
    }

    internal static double Distance(Vector3 from, Vector3 to)
    {
        double dx = (double)to.X - from.X, dz = (double)to.Z - from.Z;
        return Math.Sqrt(dx * dx + dz * dz);
    }

    private struct WalkQuestion(Func<Vector3, Vector3, bool> allowsSegment, Vector3 from, Vector3 to) : INavRouteQuestion
    {
        internal bool Allowed { get; private set; }

        public void Ask() => Allowed = allowsSegment(from, to);
    }
}
