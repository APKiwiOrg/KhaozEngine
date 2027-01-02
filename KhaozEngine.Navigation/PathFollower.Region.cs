using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace KhaozEngine.Navigation;

public sealed partial class PathFollower
{
    bool _followingRegion;
    // A query already terminal at its start has no new corridor to exhaust. It keeps the ordinary cooldown.
    bool _freshRegionTerminal;

    /// <summary>
    /// Follows a route to <paramref name="goal"/> using actual feet membership for arrival. The last
    /// Complete walk waypoint remains active until membership, regardless of AcceptRadius. Intermediate
    /// waypoints retain the configured radius and layer checks. An exhausted Partial route holds at
    /// zero motion until the shared replan cooldown permits another query. Reaching the retained
    /// Complete endpoint outside the region also makes a replan due, even for anchor drift within
    /// tolerance. A corridor not terminal when queried refreshes immediately when its terminal is
    /// reached under the configured waypoint radius and layer checks. Exact coordinate equality is
    /// not required, since movement can round differently from the grid's cell centres.
    /// A fresh query already terminal at its start keeps the ordinary cooldown until it leaves that state.
    /// A Drop locks traversal before these checks. Supported acknowledgement of a final Complete Drop
    /// is also a reached-terminal witness, so a stale route can refresh on the next tick before cooldown.
    /// Before the lock nothing is committed, so membership arrives even with a Drop still pending. A due
    /// replan is immediate when the next transition is an unlocked Drop, so its lock starts from the current
    /// route. A Drop next on the refreshed route locks in that tick under the ordinary cooldown.
    /// Existing region waypoints advance before this decision so an eligible exhausted
    /// Partial replans in the same tick. Each tick queries at most once. A freshly exhausted Partial
    /// with no cooldown returns Unreachable at zero motion and retries on the next tick.
    /// Switching between point and region calls clears the previous route and cooldown. Call
    /// <see cref="Reset"/> when target identity, shape, range or traversal profile changes.
    /// With fixed-quota planning, this tick holds at zero motion while waiting for a workspace,
    /// spending slices or awaiting adoption. Pool disposal cancels leased and queued requests.
    /// A completed route awaiting adoption remains available.
    /// </summary>
    /// <param name="feetPosition">The moving body's actual world feet position.</param>
    /// <param name="goal">The current goal predicate and its conservative anchor and extent.</param>
    /// <param name="agentRadius">Agent radius passed through to the planner on a replan.</param>
    /// <param name="dt">Timestep in seconds.</param>
    /// <exception cref="NotSupportedException">The planner does not implement <see cref="IRegionPathPlanner"/>.</exception>
    /// <exception cref="ObjectDisposedException">This tick needs to begin a region request and its pool is disposed.</exception>
    /// <exception cref="InvalidOperationException">A request call overlaps another call into the pool.</exception>
    public PathFollowOutput Tick(Vector3 feetPosition, NavGoalRegion goal, float agentRadius, float dt)
    {
        ValidateRegionTick(goal);
        return TickCore(feetPosition, goal.Anchor, agentRadius, dt, goal);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void ValidateRegionTick(NavGoalRegion goal)
    {
        ArgumentNullException.ThrowIfNull(goal);
        if (_planner is not IRegionPathPlanner)
            throw new NotSupportedException("Region following requires an IRegionPathPlanner.");
    }

    PathFollowOutput TickCore<TPlanning>(Vector3 position, Vector3 goal, float agentRadius, float dt, NavGoalRegion? region,
        bool preparingDrop, bool runs = false) where TPlanning : struct
    {
        _runs = runs;
        HeldByAChange = UnsureOfLevel = false;
        if (_drop is not null && !preparingDrop)
        {
            AdvanceDropTime(dt);
            return DropOutput();
        }
        bool followingRegion = region is not null;
        if (_followingRegion != followingRegion)
        {
            Reset<TPlanning>();
            _followingRegion = followingRegion;
        }

        Vector2 posXz = new Vector2(position.X, position.Z);
        Vector2 goalXz = new Vector2(goal.X, goal.Z);
        _cooldown = MathF.Max(0f, _cooldown - dt);

        // Point arrival keeps both proximity checks. Region arrival uses only actual feet membership.
        // An unlocked Drop commits nothing, so membership still arrives before it. Point proximity
        // cannot tell a ledge above the goal from the goal, so a pending Drop keeps owning that route.
        bool arrived = region is not null
            ? region.Contains(position)
            : Vector2.Distance(posXz, goalXz) <= _config.AcceptRadius
                && MathF.Abs(position.Y - goal.Y) <= _config.VerticalAcceptTolerance;
        if (arrived && (followingRegion || !HasPendingDrop()))
        {
            if (typeof(TPlanning) == typeof(IncrementalPlanning)) CancelPlanning();
            return Arrive();
        }

        // The body only walks a route while the map has the blocks that it was found on. One that runs for an edge has
        // a hold of its own on those that it still needs, and may be too far out to stop.
        if (typeof(TPlanning) == typeof(IncrementalPlanning) && _path is { IsCurrent: false } && _drop?.World is not { IsHeld: true })
        {
            LeaveRoute();
            _cooldown = 0f;
        }

        bool pointIntentMatches;
        bool replanned;
        if (typeof(TPlanning) == typeof(IncrementalPlanning) && region is not null && _request is not null)
        {
            if (!ContinuePlanning(position, region, agentRadius)) return HoldForPlanning();
            pointIntentMatches = replanned = true;
            goto FollowRoute;
        }

        // A reached Complete endpoint belongs only to the point intent that was queried. Retain it
        // until that check so obsolete endpoints can refresh through the single query site below.
        // Point Partial consumption stays after query eligibility, preserving its raw-goal tick.
        pointIntentMatches = goalXz == _plannedGoalXz && goal.Y == _plannedGoalY;
        bool completeAtTerminal = (followingRegion || _path?.Status == NavPathStatus.Complete)
            && AdvanceReachedWaypoints(position, posXz, retainCompleteTerminal: true);
        if (!completeAtTerminal) _freshRegionTerminal = false;
        if (!followingRegion && completeAtTerminal && pointIntentMatches)
            return Arrive();

        bool needsPlan = _path is null
            || _index >= _path.Waypoints.Count
            || (HasMoved(goal) && !GoesOnOverTheEdge(position, posXz, region))
            || completeAtTerminal
            || DistanceToActiveCorridor(posXz) > _config.CorridorTolerance;

        // A useful corridor reaching an obsolete terminal needs one immediate refresh. A fresh
        // terminal region result stays protected. Point completion clears its route and keeps cooldown.
        // A due query is also immediate before an unlocked one-way Drop, which must never launch on an
        // obsolete route. The refreshed route locks any Drop that is next in this same tick.
        bool staleCompleteTerminal = completeAtTerminal && !_freshRegionTerminal;
        replanned = needsPlan && (_cooldown == 0f || staleCompleteTerminal || DropIsNext(position, posXz));
        if (replanned)
        {
            if (typeof(TPlanning) == typeof(IncrementalPlanning) && region is not null)
            {
                if (!HasTurn())
                {
                    if (!GoesOnWhileItWaits(position, posXz, completeAtTerminal)) return HoldForPlanning();
                    replanned = false;
                    goto FollowRoute;
                }
                if (!BeginPlanning(position, region, agentRadius)) return HoldForPlanning();
                pointIntentMatches = true;
                goto FollowRoute;
            }
            _path?.LetGo();
            NavPath found = region is not null
                ? ((IRegionPathPlanner)_planner).FindPath(position, region, agentRadius, _config.Budget)
                : _planner.FindPath(position, goal, agentRadius, _config.Budget);
            if (!found.IsCurrent)
            {
                found.LetGo();
                LeaveRoute();
                _cooldown = 0f;
                HeldByAChange = true;
                return HoldForPlanning();
            }
            Take(found);
            _freshRegionTerminal = false;
            _plannedGoalXz = goalXz;
            _plannedGoalY = goal.Y;
            pointIntentMatches = true;
            _planOriginXz = posXz;
            PlannedFrom = position;
            _cooldown = _config.ReplanCooldownSeconds;
        }
        else if (typeof(TPlanning) == typeof(IncrementalPlanning)) LeaveTurn();

    FollowRoute:
        // Supported preparation keeps the existing endpoints and preview unless the goal actually refreshed.
        if (_drop is not null) return DropOutput();

        if (_path is null || _path.Status == NavPathStatus.Unreachable || _path.Waypoints.Count == 0)
        {
            // No current point result exists when cooldown defers a query after completion or
            // retargeting a failed query. That wait is not a planner failure for the current intent.
            PathFollowState state = !followingRegion && !replanned && (_path is null || !pointIntentMatches)
                ? PathFollowState.WaitingForPath : PathFollowState.Unreachable;
            return new PathFollowOutput { WorldDir = Vector2.Zero, State = state, ActiveWaypoint = Vector2.Zero, HopStart = Vector2.Zero };
        }

        if (!followingRegion || replanned)
        {
            bool terminalAfterPlan = AdvanceReachedWaypoints(position, posXz, followingRegion);
            _freshRegionTerminal = followingRegion && terminalAfterPlan;
        }
        IReadOnlyList<NavWaypoint> waypoints = _path.Waypoints;
        if (_index >= waypoints.Count)
        {
            if (followingRegion)
            {
                // Keep the exhausted Partial and its index internally so later cooldown ticks can
                // distinguish waiting from an unreachable query. ActivePath hides consumed routes.
                PathFollowState state = _cooldown > 0f ? PathFollowState.WaitingForPath : PathFollowState.Unreachable;
                return new PathFollowOutput { WorldDir = Vector2.Zero, State = state, ActiveWaypoint = Vector2.Zero, HopStart = Vector2.Zero };
            }

            NavPathStatus status = _path.Status;
            LeaveRoute();
            if (status == NavPathStatus.Complete)
            {
                return pointIntentMatches ? Arrive()
                    : new PathFollowOutput { WorldDir = Vector2.Zero, State = PathFollowState.WaitingForPath, ActiveWaypoint = Vector2.Zero, HopStart = Vector2.Zero };
            }

            // Preserve the point overload's raw-goal steering on Partial exhaustion.
            Vector2 towardGoal = Direction(goalXz - posXz);
            return new PathFollowOutput { WorldDir = towardGoal, State = PathFollowState.Following, ActiveWaypoint = Vector2.Zero, HopStart = Vector2.Zero };
        }

        if (TryDrop(out PathFollowOutput dropping)) return dropping;
        NavWaypoint active = waypoints[_index];
        if (active.Kind == NavWaypointKind.Hop)
        {
            Vector2 hopStart = _index == 0 ? _planOriginXz : waypoints[_index - 1].Position;
            return new PathFollowOutput { WorldDir = Vector2.Zero, State = PathFollowState.Hopping, ActiveWaypoint = active.Position, HopStart = hopStart };
        }

        return new PathFollowOutput { WorldDir = Direction(active.Position - posXz), State = PathFollowState.Following, ActiveWaypoint = active.Position, HopStart = Vector2.Zero };
    }

    // A point on another floor can lie right above the feet, and one that they stand on stays active while its level is
    // unknown.
    static Vector2 Direction(Vector2 offset) => offset.LengthSquared() > 0f ? Vector2.Normalize(offset) : Vector2.Zero;

    PathFollowOutput Arrive()
    {
        EndDrop();
        LeaveRoute();
        _freshRegionTerminal = false;
        return new PathFollowOutput { WorldDir = Vector2.Zero, State = PathFollowState.Arrived, ActiveWaypoint = Vector2.Zero, HopStart = Vector2.Zero };
    }

    // Returns true at a reached Complete endpoint without consuming it when requested, so arrival
    // can validate current region membership or the point intent before retiring the route. A final
    // Drop's supported acknowledgement preserves that witness after consuming its landing marker.
    bool AdvanceReachedWaypoints(Vector3 position, Vector2 posXz, bool retainCompleteTerminal)
    {
        if (_path is null || _path.Status == NavPathStatus.Unreachable)
            return false;

        IReadOnlyList<NavWaypoint> waypoints = _path.Waypoints;
        while (_index < waypoints.Count && waypoints[_index].Kind != NavWaypointKind.Drop
            && Reached(_index, position, posXz))
        {
            if (retainCompleteTerminal && _path.Status == NavPathStatus.Complete && _index == waypoints.Count - 1)
                return true;
            GoOnToNextWaypoint();
        }

        return retainCompleteTerminal && _path.Status == NavPathStatus.Complete
            && _index == waypoints.Count && _index > 0
            && waypoints[_index - 1].Kind == NavWaypointKind.Drop;
    }

    void GoOnToNextWaypoint()
    {
        _index++;
        WaypointsPassed++;
    }

    // The level is asked last, because over the blocks of a path world it is a question of its own.
    bool Reached(int index, Vector3 feet, Vector2 posXz)
    {
        bool near = Vector2.Distance(posXz, _path!.Waypoints[index].Position) <= _config.AcceptRadius
            || (_config.ConsumePassedCollinearWaypoints && PassedWaypoint(index, posXz));
        Level = null;
        if (!near || _map is null) return near;
        NavRouteAnswer level = _map.OnLevel(_path, index, _planOriginXz, feet);
        Level = level;
        // A missing block gives no answer either, but on a map that stays.
        if (level == NavRouteAnswer.Unknown && !_path.IsOnTheSameMap) HeldByAChange = true;
        if (level == NavRouteAnswer.Unsure) UnsureOfLevel = true;
        return level == NavRouteAnswer.Yes;
    }
}
