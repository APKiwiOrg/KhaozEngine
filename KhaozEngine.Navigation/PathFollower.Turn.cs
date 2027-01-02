using System.Numerics;

namespace KhaozEngine.Navigation;

public sealed partial class PathFollower
{
    // Null unless the movers of the pool take turns.
    readonly LeasedPlanWorkspaces? _turns;

    /// <summary>What this follower has in a pool whose movers take turns.</summary>
    internal PlanningTurn? Turn { get; }

    /// <summary>Whether it wants a route and others plan first.</summary>
    internal bool WaitsForItsTurn => Turn is { Waits: PlanningWait.Turn };

    // A mover that did not tick during its search, as one in the air, has neither its place nor a number.
    bool LostItsTurn => Turn is { State: PlanningTurn.Step.Idle };

    /// <summary>What keeps it from its route.</summary>
    internal PlanningWait Waits => Turn?.Waits
        ?? (_request is { State: PathPlanState.Pending, WaitsForMap: true } ? PlanningWait.Block : PlanningWait.None);

    /// <summary>Drops the route and plans again from where the body is then, with the number that it has.</summary>
    internal void PlanAnew<TPlanning>() where TPlanning : struct
    {
        if (typeof(TPlanning) == typeof(IncrementalPlanning)) EndRequest();
        // Without it the next tick takes the same order for a new one.
        bool followingRegion = _followingRegion;
        ResetState();
        _followingRegion = followingRegion;
    }

    // The question is only put when its search begins, from where the body is then to where the goal is then. Until then the
    // follower asks on every tick, and a cooldown that still runs would keep it from that.
    bool HasTurn()
    {
        if (Turn is null || _turns!.HasTurn(Turn)) return true;
        _cooldown = 0f;
        return false;
    }

    // A follower that waits for its turn goes on as during its cooldown. It stands where that route ends and before a Drop,
    // which must not begin on an obsolete route.
    bool GoesOnWhileItWaits(Vector3 position, Vector2 posXz, bool atTerminal)
        => _path is { } path && (path.Status == NavPathStatus.Unreachable
            || (!atTerminal && _index < path.Waypoints.Count && !DropIsNext(position, posXz)));

    void LeaveTurn()
    {
        if (Turn is { State: not PlanningTurn.Step.Idle }) _turns!.LeaveTurn(Turn);
    }

    // The wait for a turn belongs to the follower and outlives a request that has no place.
    void EndRequest()
    {
        if (_request is null) return;
        if (_request is LeasedPathRequest { Slot: < 0 } waiting) waiting.Turn = null;
        _request.Cancel();
        _request.Result?.LetGo();
        _request = null;
        _requestGoal = null;
    }
}
