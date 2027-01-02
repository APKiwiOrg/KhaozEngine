using System;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace KhaozEngine.Navigation;

public sealed partial class PathFollower
{
    // Value-type specializations compile out request work on the synchronous path. The mover shares
    // the selection so neither one tests the option inside a waypoint loop or twice on a mover tick.
    /// <summary>Tick specialization for synchronous queries.</summary>
    internal readonly struct SynchronousPlanning;

    /// <summary>Tick specialization that also handles fixed-quota region requests.</summary>
    internal readonly struct IncrementalPlanning;

    Vector3 _requestOrigin;
    NavGoalRegion? _requestGoal;

    static readonly PathWorkBudget WholeQuestion = new(int.MaxValue);

    /// <summary>Whether this follower uses requests for region planning.</summary>
    internal bool UsesPlanning { get; }

    PathWorkBudget Quota => _config.Planning?.Quota ?? WholeQuestion;

    /// <summary>
    /// True while the owner is waiting for a workspace, still planning, or holding a completed route that a
    /// later tick has yet to adopt or drop. Reset and cancellation clear the flag. Pool disposal cancels leased and
    /// queued work immediately, and completed results remain available for adoption. The flag describes the
    /// request and not the tick's output: an owner can report another status while it is set, such as a
    /// suspended mover that makes no planning call on that tick.
    /// </summary>
    /// <remarks>Read on the same serialized sequence as the owner's ticks and resets.</remarks>
    public bool PlanningPending => _request is { State: not PathPlanState.Cancelled };

    /// <summary>Whether the last tick could not tell how far the body came, because the map changed around it.</summary>
    internal bool HeldByAChange { get; private set; }

    /// <summary>Whether the last tick left a waypoint active because nothing under the feet tells the level.</summary>
    internal bool UnsureOfLevel { get; private set; }

    /// <summary>What the map said about the level at the active waypoint, or null when the body is not there.</summary>
    internal NavRouteAnswer? Level { get; private set; }

    /// <summary>Counts the waypoints that the body passed, over all its routes. A landing passes that of its drop.</summary>
    internal int WaypointsPassed { get; private set; }

    /// <summary>The feet from which the active route was found.</summary>
    internal Vector3 PlannedFrom { get; private set; }

    /// <summary>Whether the cooldown after the last plan is over.</summary>
    internal bool MayPlan => _cooldown == 0f;

    /// <summary>Releases a leased or waiting request and drops any ready result without resetting the route.</summary>
    internal void CancelPlanning()
    {
        if (_request is null) return;
        _request.Cancel();
        _request.Result?.LetGo();
        _request = null;
        _requestGoal = null;
    }

    /// <summary>Resets from a tick that has already selected its planning mode.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Reset<TPlanning>() where TPlanning : struct
    {
        if (typeof(TPlanning) == typeof(IncrementalPlanning)) CancelPlanning();
        ResetState();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    PathFollowOutput TickCore(Vector3 position, Vector3 goal, float agentRadius, float dt, NavGoalRegion? region,
        bool preparingDrop = false)
        => UsesPlanning
            ? TickCore<IncrementalPlanning>(position, goal, agentRadius, dt, region, preparingDrop)
            : TickCore<SynchronousPlanning>(position, goal, agentRadius, dt, region, preparingDrop);

    /// <summary>Ticks a region caller using the planning mode it already selected.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal PathFollowOutput TickRegion<TPlanning>(Vector3 feet, NavGoalRegion goal, float radius, float dt)
        where TPlanning : struct
    {
        ValidateRegionTick(goal);
        return TickCore<TPlanning>(feet, goal.Anchor, radius, dt, goal, preparingDrop: false);
    }

    /// <summary>Ticks the supported preparation of a caller that already selected its planning mode.
    /// The host must have advanced the Drop cooldown once.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal PathFollowOutput TickDropPreparation<TPlanning>(Vector3 feet, NavGoalRegion goal, float radius,
        bool runs = false) where TPlanning : struct
    {
        if (_drop is null) throw new InvalidOperationException("No active Drop to prepare.");
        return TickCore<TPlanning>(feet, goal.Anchor, radius, 0f, goal, preparingDrop: true, runs);
    }

    NavRouteMap? ResolvePlanningMap(NavRouteMap? map)
    {
        if (_config.Planning is not { } planning)
            return _planner is IIncrementalRegionPathPlanner { AlwaysRequests: true } world ? world.RouteMap : map;
        if (_planner is not IIncrementalRegionPathPlanner { SupportsRequests: true } incremental)
            throw new ArgumentException("Planning needs a region planner that supports requests.", "config");
        NavRouteMap plannerMap = incremental.RouteMap;
        if (map is not null && !map.IsSameAs(plannerMap))
            throw new ArgumentException("The space must be the request planner's navigation space.", "space");
        incremental.ValidateWorkspaces(planning.Workspaces, _config.Budget);
        return plannerMap;
    }

    bool BeginPlanning(Vector3 position, NavGoalRegion region, float radius)
    {
        PathPlanRequest request = ((IIncrementalRegionPathPlanner)_planner)
            .BeginPath(position, region, radius, _config.Budget, _config.Planning?.Workspaces);
        _request = request;
        _requestOrigin = position;
        _requestGoal = region;
        if (!_runs) TurnBack();
        _freshRegionTerminal = false;
        request.Advance(Quota);
        if (request.Result is not { } path) return false;

        if (!path.IsCurrent)
        {
            path.LetGo();
            _cooldown = 0f;
            return false;
        }

        Adopt(path);
        return true;
    }

    bool ContinuePlanning(Vector3 position, NavGoalRegion region, float radius)
    {
        PathPlanRequest request = _request!;
        if (request.State == PathPlanState.Pending)
        {
            if (request.WaitsForMap && _cooldown == 0f && IsOutdated(request, position, region))
            {
                CancelPlanning();
                bool ready = BeginPlanning(position, region, radius);
                if (!ready) _cooldown = _config.ReplanCooldownSeconds;
                return ready;
            }
            request.Advance(Quota);
            // Even its final slice holds. The next owner call decides whether to adopt.
            if (_config.Planning is not null || request.Result is null) return false;
        }
        if (request.Result is { } path)
        {
            NavRouteAnswer serves = Serves(request, path, position);
            if (serves == NavRouteAnswer.Yes)
            {
                Adopt(path);
                return true;
            }
            // The map changes right now. The next tick finds out.
            if (serves == NavRouteAnswer.Unknown && path.IsCurrent) return false;
        }

        CancelPlanning();
        return BeginPlanning(position, region, radius);
    }

    // A block can take any time to come, so a question that waits for one follows its goal and its body.
    bool IsOutdated(PathPlanRequest request, Vector3 position, NavGoalRegion region)
        => !ReferenceEquals(region, _requestGoal) || !StartsFrom(request, position);

    // Whether a finished route also begins where the body is now, on the map that the route was found on.
    NavRouteAnswer Serves(PathPlanRequest request, NavPath path, Vector3 position)
    {
        if (NavNativePathRequest.SameBits(_requestOrigin, position))
            return path.IsCurrent ? NavRouteAnswer.Yes : NavRouteAnswer.No;
        var question = new StartQuestion(this, request, position);
        if (!path.TryAsk(ref question)) return NavRouteAnswer.Unknown;
        return question.Starts ? NavRouteAnswer.Yes : NavRouteAnswer.No;
    }

    // A map that is gone ends the request here, because the owner gets the exception and cannot ask again.
    bool StartsFrom(PathPlanRequest request, Vector3 position)
    {
        try
        {
            return request.StartsFrom(position);
        }
        catch
        {
            CancelPlanning();
            throw;
        }
    }

    struct StartQuestion(PathFollower follower, PathPlanRequest request, Vector3 position) : INavRouteQuestion
    {
        internal bool Starts { get; private set; }

        public void Ask() => Starts = follower.StartsFrom(request, position);
    }

    void Adopt(NavPath path)
    {
        Vector3 anchor = _requestGoal!.Anchor;
        _request = null;
        _requestGoal = null;
        Take(path);
        _freshRegionTerminal = false;
        _plannedGoalXz = new(anchor.X, anchor.Z);
        _plannedGoalY = anchor.Y;
        _planOriginXz = new(_requestOrigin.X, _requestOrigin.Z);
        PlannedFrom = _requestOrigin;
        _cooldown = _config.ReplanCooldownSeconds;
    }

    static PathFollowOutput HoldForPlanning() => new() { State = PathFollowState.WaitingForPath };
}
