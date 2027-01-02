using System;
using System.Numerics;

namespace KhaozEngine.Navigation;

/// <summary>
/// Engine-owned region planning in slices under a <see cref="PathWorkBudget"/>. Keep this
/// capability internal so the engine controls the checks that bind a follower to its planner's
/// navigation space and authorize its workspace pool.
/// A request returns the same route as the synchronous <see cref="IRegionPathPlanner.FindPath(Vector3,
/// NavGoalRegion, float, PathQueryBudget)"/>.
/// </summary>
internal interface IIncrementalRegionPathPlanner : IRegionPathPlanner
{
    /// <summary>Whether this planner can run every engine-owned query operation under a request quota.</summary>
    bool SupportsRequests { get; }

    /// <summary>Whether every region route comes through a request, also without a quota, because it can wait for a part
    /// of the map.</summary>
    bool AlwaysRequests { get; }

    /// <summary>The map that this planner's requests are answered on when <see cref="SupportsRequests"/> is true.</summary>
    NavRouteMap RouteMap { get; }

    /// <summary>Creates a pool of search workspaces that refuses a query above <paramref name="largestBudget"/>.</summary>
    /// <exception cref="NotSupportedException">The planner requires synchronous queries. Region goals require surface
    /// heights on every grid layer.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is below one or
    /// <paramref name="largestBudget"/> has a NaN snap radius.</exception>
    PathPlanWorkspaces CreateWorkspaces(int count, PathQueryBudget largestBudget);

    /// <summary>Checks eligibility, ownership and declared budget before a follower keeps this pool.</summary>
    /// <exception cref="ArgumentException">The planner requires synchronous queries, the pool belongs to a
    /// different planner, or the budget exceeds a declared limit.</exception>
    /// <exception cref="ObjectDisposedException">The pool is disposed.</exception>
    /// <exception cref="InvalidOperationException">The call overlaps another call into the pool.</exception>
    void ValidateWorkspaces(PathPlanWorkspaces workspaces, PathQueryBudget budget);

    /// <summary>
    /// Freezes <paramref name="start"/>, <paramref name="goal"/>, <paramref name="agentRadius"/> and
    /// <paramref name="budget"/> into a pending request and spends no work. The request takes a free workspace from
    /// <paramref name="workspaces"/> now when nothing waits, else it joins the pool's queue. The owner advances it
    /// in the same call. The goal's predicate must stay pure until the first advance that holds a workspace.
    /// <paramref name="workspaces"/> can be null for a planner with <see cref="AlwaysRequests"/>. Where movers take
    /// turns, the request works only while the mover of <paramref name="turn"/> has a place.
    /// </summary>
    /// <exception cref="NotSupportedException">The planner requires synchronous queries. Check
    /// <see cref="SupportsRequests"/> before creating a workspace or beginning a request.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="goal"/> or <paramref name="workspaces"/> is
    /// null.</exception>
    /// <exception cref="ArgumentException"><paramref name="workspaces"/> belongs to another planner, or
    /// the query budget exceeds either declared limit or has a NaN snap radius.</exception>
    /// <exception cref="InvalidOperationException">The call overlaps another call into the same pool.</exception>
    /// <exception cref="ObjectDisposedException"><paramref name="workspaces"/> is disposed.</exception>
    PathPlanRequest BeginPath(Vector3 start, NavGoalRegion goal, float agentRadius, PathQueryBudget budget,
        PathPlanWorkspaces? workspaces, PlanningTurn? turn = null);
}
