using System;
using System.Collections.Generic;
using System.Numerics;

namespace KhaozEngine.Navigation;

public sealed partial class PathFollower
{
    // Whether the body of the active Drop runs for the edge and is still on the ground. A goal that moves all the time
    // would otherwise call it back from every run.
    bool _runs;

    /// <summary>Whether a question can take more than one tick although the map has every block.</summary>
    internal bool AsksInSlices => _config.Planning is not null;

    /// <summary>Whether a goal is farther from the one of the route than the tolerance allows.</summary>
    internal bool HasMoved(Vector3 goal)
        => Vector2.Distance(new(goal.X, goal.Z), _plannedGoalXz) > _config.GoalRetargetTolerance
            || MathF.Abs(goal.Y - _plannedGoalY) > _config.GoalRetargetVerticalTolerance;

    /// <summary>The active Drop without a look at the route.</summary>
    internal PathFollowOutput GoOnWithDrop() => DropOutput();

    // Puts a new route in the place of the old one. The run goes on when the same Drop comes first on it.
    void Take(NavPath path)
    {
        NavRouteDrop? same = null;
        int index = 0;
        if (_runs && StaysOnDrop(path, out NavRouteDrop drop, out int landing)) (same, index) = (drop, landing);
        EndDrop();
        _path?.LetGo();
        _path = path;
        _index = index;
        _drop = same;
    }

    bool StaysOnDrop(NavPath path, out NavRouteDrop drop, out int landing)
    {
        drop = default;
        IReadOnlyList<NavWaypoint> waypoints = path.Waypoints;
        landing = 0;
        while (landing < waypoints.Count && waypoints[landing].Kind == NavWaypointKind.Walk) landing++;
        return landing > 0 && landing < waypoints.Count && waypoints[landing].Kind == NavWaypointKind.Drop &&
            _map!.Drop(path, landing, out drop) == NavRouteAnswer.Yes && drop.Traversal == _drop?.Traversal;
    }

    void TurnBack()
    {
        LeaveRoute();
        EndDrop();
    }
}
