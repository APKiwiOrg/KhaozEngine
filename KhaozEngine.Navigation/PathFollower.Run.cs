using System;
using System.Collections.Generic;
using System.Numerics;

namespace KhaozEngine.Navigation;

public sealed partial class PathFollower
{
    // Whether the body of the active Drop runs for the edge and is still on the ground. A goal that moves all the time
    // would otherwise call it back from every run.
    bool _runs;

    /// <summary>Whether the owner asks <see cref="LeadsTo"/> before its body leaves the ground.</summary>
    internal bool OwnerChecksDepartures { get; init; }

    /// <summary>Whether only the step that leaves the ground asks about a goal that moved. A question in slices stops the
    /// body, and each step before that one can be taken back.</summary>
    internal bool AsksAtDeparture => OwnerChecksDepartures && _config.Planning is not null;

    bool HasMoved(Vector3 goal)
        => Vector2.Distance(new(goal.X, goal.Z), _plannedGoalXz) > _config.GoalRetargetTolerance
            || MathF.Abs(goal.Y - _plannedGoalY) > _config.GoalRetargetVerticalTolerance;

    /// <summary>Whether the route leads to a goal as it is now: it was found for a place within the tolerances, or its end
    /// lies in the region, or one straight walk leads on from there as far as the goal has moved.</summary>
    internal bool LeadsTo(NavGoalRegion goal, Func<Vector3, Vector3, bool> walks)
    {
        if (!HasMoved(goal.Anchor)) return true;
        Vector3 end = default;
        if (_path is not { } path ||
            _map!.FindRest(path, new(ref end), path.Waypoints.Count - 1) != NavRouteAnswer.Yes) return false;
        if (path.Status == NavPathStatus.Complete && goal.Contains(end)) return true;
        // Moved as far as the goal, the end lies as near to it as it lay to the old one. So the route is as good an answer
        // as it was, also where it ends short of its goal.
        Vector3 moved = end + goal.Anchor - new Vector3(_plannedGoalXz.X, _plannedGoalY, _plannedGoalXz.Y);
        var walk = new WalkQuestion(walks, end, moved);
        return path.TryAsk(ref walk) && walk.Allowed;
    }

    struct WalkQuestion(Func<Vector3, Vector3, bool> walks, Vector3 from, Vector3 to) : INavRouteQuestion
    {
        internal bool Allowed { get; private set; }

        public void Ask() => Allowed = walks(from, to);
    }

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
