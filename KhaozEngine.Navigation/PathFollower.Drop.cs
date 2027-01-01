using System;
using System.Collections.Generic;
using System.Numerics;

namespace KhaozEngine.Navigation;

public sealed partial class PathFollower
{
    NavRouteDrop? _drop;

    /// <summary>Whether the follower keeps the endpoints of a Drop until it is completed, reset or planned anew.</summary>
    internal bool HasDrop => _drop is not null;

    /// <summary>What the body of the active Drop asks over a path world.</summary>
    internal NavWorldDrop? WorldDrop => _drop?.World;

    // The one way out of a Drop, because its body can hold blocks until then.
    void EndDrop()
    {
        _drop?.World?.LetGo();
        _drop = null;
    }

    /// <summary>Advances the active lock's clock without selecting a route or changing its landing.
    /// A wrapper that resumes following in this tick must pass zero elapsed time to that selection.</summary>
    internal void AdvanceDropTime(float dt)
    {
        if (_drop is null) throw new InvalidOperationException("No active Drop to advance.");
        _cooldown = MathF.Max(0f, _cooldown - dt);
    }

    /// <summary>Reconsiders a host's still-supported preparation through the ordinary query site.
    /// The host must advance the clock once first and must never call this after issuing departure.
    /// Membership or a due refresh may release the untraversed lock without acknowledging a landing.</summary>
    internal PathFollowOutput TickDropPreparation(Vector3 feet, NavGoalRegion goal, float agentRadius)
    {
        if (_drop is null) throw new InvalidOperationException("No active Drop to prepare.");
        return TickCore(feet, goal.Anchor, agentRadius, 0f, goal, preparingDrop: true);
    }

    /// <summary>Point-query counterpart of reversible supported preparation. The host advances time first.</summary>
    internal PathFollowOutput TickDropPreparation(Vector3 feet, Vector3 goal, float agentRadius)
    {
        if (_drop is null) throw new InvalidOperationException("No active Drop to prepare.");
        return TickCore(feet, goal, agentRadius, 0f, region: null, preparingDrop: true);
    }

    /// <summary>Acknowledges the active Drop's supported landing. The host must verify actual non-swimming
    /// support at the named landing with its movement controller. Advances exactly this transition and permits
    /// subsequent goal retargeting. A final Complete Drop remains a reached-terminal witness for the next
    /// tick's current region membership or point-intent check. Navigation itself reads no physics.</summary>
    /// <exception cref="InvalidOperationException">There is no active Drop to acknowledge.</exception>
    public void CompleteDrop()
    {
        if (_drop is null) throw new InvalidOperationException("No active Drop to complete.");
        _index++;
        EndDrop();
        // A goal that moved during the run was asked for from there.
        CancelPlanning();
    }

    bool HasPendingDrop()
    {
        if (_path is null) return false;
        for (int i = _index; i < _path.Waypoints.Count; i++)
            if (_path.Waypoints[i].Kind == NavWaypointKind.Drop) return true;
        return false;
    }

    // Whether this tick's waypoint advance stops at an unlocked Drop. Reads without consuming, so a point
    // Partial route keeps its consumption after query eligibility.
    bool DropIsNext(Vector3 position, Vector2 posXz)
    {
        if (_path is null || _path.Status == NavPathStatus.Unreachable) return false;
        IReadOnlyList<NavWaypoint> waypoints = _path.Waypoints;
        int index = _index;
        while (index < waypoints.Count && waypoints[index].Kind != NavWaypointKind.Drop && Reached(index, position, posXz))
            index++;
        return index < waypoints.Count && waypoints[index].Kind == NavWaypointKind.Drop;
    }

    bool TryDrop(out PathFollowOutput output)
    {
        output = default;
        if (_path is null || _index >= _path.Waypoints.Count ||
            _path.Waypoints[_index].Kind != NavWaypointKind.Drop) return false;
        if (_map is null) throw new InvalidOperationException("A Drop requires a physical NavSpace.");
        NavRouteAnswer found = _map.Drop(_path, _index, out NavRouteDrop drop);
        if (found == NavRouteAnswer.Unknown)
        {
            HeldByAChange = true;
            output = HoldForPlanning();
            return true;
        }
        _drop = found == NavRouteAnswer.Yes ? drop : null;
        output = _drop is not null ? DropOutput()
            : new() { State = PathFollowState.Dropping, ActiveWaypoint = _path.Waypoints[_index].Position };
        return true;
    }

    PathFollowOutput DropOutput()
    {
        NavDropTraversal traversal = _drop!.Value.Traversal;
        return new()
        {
            State = PathFollowState.Dropping,
            ActiveWaypoint = new(traversal.LandingFeet.X, traversal.LandingFeet.Z),
            DropTraversal = traversal,
        };
    }
}
