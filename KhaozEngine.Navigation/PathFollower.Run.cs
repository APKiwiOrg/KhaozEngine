using System.Collections.Generic;

namespace KhaozEngine.Navigation;

public sealed partial class PathFollower
{
    // Whether the body of the active Drop runs for the edge and is still on the ground. A goal that moves all the time
    // would otherwise call it back from every run.
    bool _runs;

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

    // The body of a run does not stand still for a question about its goal.
    PathFollowOutput GoOnWhilePlanning() => _drop is not null ? DropOutput() : HoldForPlanning();
}
