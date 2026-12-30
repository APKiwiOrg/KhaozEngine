using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;

namespace KhaozEngine.Tests.Movement;

/// <summary>The straightening of the managed search, kept beside it to judge the native one.</summary>
internal sealed class ManagedRouteStraightener(IRegionPathPlanner inner, NavSpace space,
    Func<Vector3, Vector3, bool> allowsSegment) : IStraighteningPlanner
{
    private const float SideOffsetCells = 0.499f;
    private bool _fallBack;

    public NavPath? LastStraightened { get; private set; }

    public void FallBackOnce() => _fallBack = true;

    public NavPath FindPath(Vector3 start, Vector3 goal, float agentRadius, PathQueryBudget budget)
        => Straighten(start, inner.FindPath(start, goal, agentRadius, budget));

    public NavPath FindPath(Vector3 start, NavGoalRegion goal, float agentRadius, PathQueryBudget budget)
        => Straighten(start, inner.FindPath(start, goal, agentRadius, budget));

    private NavPath Straighten(Vector3 start, NavPath raw)
    {
        LastStraightened = null;
        if (_fallBack)
        {
            _fallBack = false;
            return raw;
        }

        IReadOnlyList<NavWaypoint> wp = raw.Waypoints;
        int n = wp.Count;
        if (raw.Status == NavPathStatus.Unreachable || n < 2) return raw;
        for (int i = 0; i < n; i++)
            if (!TryFeet(wp[i], out _)) return raw;
        int startLayer = space.LayerAt(start);
        var kept = new List<NavWaypoint>(n);
        Vector3 anchorFeet = start;
        bool anchorKnown = true;
        int anchorLayer = startLayer;
        for (int a = -1; a < n - 1;)
        {
            int best = a + 1;
            for (int j = a + 2; j < n && anchorKnown && !Mandatory(wp, best, startLayer); j++)
            {
                if (wp[j].Kind != NavWaypointKind.Walk || wp[j].Layer != anchorLayer) break;
                if (!TryFeet(wp[j], out Vector3 feet) || !Clear(anchorFeet, feet, anchorLayer)) break;
                best = j;
            }
            kept.Add(wp[best]);
            a = best;
            anchorKnown = TryFeet(wp[best], out anchorFeet);
            anchorLayer = wp[best].Layer;
        }
        if (kept.Count == n) return raw;
        return LastStraightened = new NavPath(raw.Status, kept);
    }

    private static bool Mandatory(IReadOnlyList<NavWaypoint> wp, int i, int startLayer)
    {
        if (i == wp.Count - 1 || wp[i].Kind != NavWaypointKind.Walk) return true;
        int previousLayer = i == 0 ? startLayer : wp[i - 1].Layer;
        return wp[i].Layer != previousLayer || wp[i + 1].Kind != NavWaypointKind.Walk || wp[i + 1].Layer != wp[i].Layer;
    }

    private bool TryFeet(NavWaypoint waypoint, out Vector3 feet)
    {
        feet = default;
        if ((uint)waypoint.Layer >= (uint)space.Layers.Count ||
            !float.IsFinite(waypoint.Position.X) || !float.IsFinite(waypoint.Position.Y)) return false;
        NavGrid grid = space.Layers[waypoint.Layer];
        (int x, int z) = grid.CellOf(waypoint.Position.X, waypoint.Position.Y);
        float? height = grid.RestingHeightAt(x, z);
        feet = new Vector3(waypoint.Position.X, height ?? 0f, waypoint.Position.Y);
        return height.HasValue && float.IsFinite(height.Value);
    }

    private bool Clear(Vector3 from, Vector3 to, int layer)
    {
        if (!allowsSegment(from, to)) return false;
        double dx = (double)to.X - from.X, dz = (double)to.Z - from.Z;
        double length = Math.Sqrt(dx * dx + dz * dz);
        if (length == 0d) return true;
        double scale = SideOffsetCells * (double)space.Layers[layer].CellSize / length;
        double ox = -dz * scale, oz = dx * scale;
        return allowsSegment(Offset(from, ox, oz), Offset(to, ox, oz)) &&
            allowsSegment(Offset(from, -ox, -oz), Offset(to, -ox, -oz));
    }

    private static Vector3 Offset(Vector3 feet, double ox, double oz)
        => new((float)(feet.X + ox), feet.Y, (float)(feet.Z + oz));
}
