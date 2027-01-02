using System;
using System.Collections.Generic;
using System.Numerics;

namespace KhaozEngine.Navigation;

/// <summary>
/// Where a <see cref="PathFollower"/> stands relative to its goal after a tick.
/// </summary>
public enum PathFollowState
{
    /// <summary>Steering toward the active waypoint or the raw goal. <see cref="PathFollowOutput.WorldDir"/>
    /// is a unit vector, or zero when that point has no horizontal offset from the agent.</summary>
    Following,

    /// <summary>The goal has been reached. Region following requires actual membership. Point following
    /// arrives either by the arrival shortcut (within
    /// <see cref="PathFollowConfig.AcceptRadius"/> of the goal in XZ AND within
    /// <see cref="PathFollowConfig.VerticalAcceptTolerance"/> of it in Y) or by consuming a
    /// <see cref="NavPathStatus.Complete"/> path to its end for the same point intent, including a
    /// planner-selected snapped endpoint. The stored path was cleared.</summary>
    Arrived,

    /// <summary>The planner could not provide a usable route toward the goal. The follower keeps retrying, gated by
    /// <see cref="PathFollowConfig.ReplanCooldownSeconds"/>, in case the world changes.</summary>
    Unreachable,

    /// <summary>Steering toward a hop link's landing. Ground steering is suspended
    /// (<see cref="PathFollowOutput.WorldDir"/> is zero) while the consumer drives its own lunge motion from
    /// <see cref="PathFollowOutput.HopStart"/> to <see cref="PathFollowOutput.ActiveWaypoint"/>. The follower
    /// resumes <see cref="Following"/> (or <see cref="Arrived"/>) once the agent reaches the landing.</summary>
    Hopping,

    /// <summary>Steering holds at zero while a point replan is deferred, an exhausted region Partial waits
    /// for cooldown, or a region request waits for a workspace, spends slices or awaits adoption.</summary>
    WaitingForPath,

    /// <summary>An unpowered Drop owns traversal until the host acknowledges supported landing.
    /// Ordinary steering is zero and the physical source and landing remain fixed.</summary>
    Dropping,
}

/// <summary>
/// Per-tick steering result from <see cref="PathFollower"/>. This is the raw follow direction only:
/// a dynamic-avoidance layer (steering around other agents or late-appearing obstacles) is expected to
/// run after the follower and before <c>CharacterMovement.StepTowards</c>, adjusting
/// <see cref="WorldDir"/> without touching the follower's own path state.
/// </summary>
public readonly struct PathFollowOutput
{
    /// <summary>Desired horizontal travel direction in world space (XZ), unit length while
    /// <see cref="State"/> is <see cref="PathFollowState.Following"/>. Zero in other states, and while the point
    /// that the agent follows has no horizontal offset from it, as one on the floor above. Feeds
    /// <c>CharacterMovement.StepTowards</c> directly, or an intermediate avoidance pass first.</summary>
    public Vector2 WorldDir { get; init; }

    /// <summary>The fixed certified endpoints while Dropping. Null in every other state.</summary>
    public NavDropTraversal? DropTraversal { get; init; }

    /// <summary>Where the follower stands this tick.</summary>
    public PathFollowState State { get; init; }

    /// <summary>The waypoint this tick is working toward: the point <see cref="WorldDir"/> steers at while
    /// <see cref="State"/> is <see cref="PathFollowState.Following"/>, or the hop landing (paired with
    /// <see cref="HopStart"/>) while <see cref="State"/> is <see cref="PathFollowState.Hopping"/>. Zero when
    /// there is no stored waypoint to name: <see cref="PathFollowState.Arrived"/>,
    /// <see cref="PathFollowState.Unreachable"/>, <see cref="PathFollowState.WaitingForPath"/>, and the
    /// point overload's raw-goal steer after consuming a <see cref="NavPathStatus.Partial"/> path.</summary>
    public Vector2 ActiveWaypoint { get; init; }

    /// <summary>The takeoff position (world XZ) of the hop in progress while <see cref="State"/> is
    /// <see cref="PathFollowState.Hopping"/>, and <see cref="Vector2.Zero"/> otherwise. Paired with
    /// <see cref="ActiveWaypoint"/> (the landing) it gives the consumer both ends of the lunge. Resolve each
    /// end's Y from the layer's grid via <see cref="NavGrid.RestingHeightAt"/>, the follower stores no Y.</summary>
    public Vector2 HopStart { get; init; }
}

/// <summary>
/// Tuning knobs for a <see cref="PathFollower"/>: how close counts as arrival, how far the goal or the
/// agent may drift from the planned route before a replan is due, and how often replans may fire.
/// </summary>
public sealed class PathFollowConfig
{
    /// <summary>Distance (world units) at which an intermediate waypoint or point goal is reached.
    /// Measured in XZ, so point goals must also pass <see cref="VerticalAcceptTolerance"/>. Region arrival
    /// requires actual membership, including at the final Complete waypoint.</summary>
    public float AcceptRadius { get; init; } = 0.6f;

    /// <summary>When true, the waypoint advance also consumes an active waypoint the agent has passed rather
    /// than landed on, provided it is a <see cref="NavPath.IsCollinearPassThrough"/> waypoint on the agent's
    /// layer and the feet sit at or beyond it on the line to its successor, within
    /// <see cref="AcceptRadius"/> plus four float steps of that line. Corners, reversals, layer changes, hops,
    /// waypoint 0 and a route's final waypoint still need <see cref="AcceptRadius"/> proximity or region
    /// membership. Default false, which keeps proximity as the only advance.</summary>
    public bool ConsumePassedCollinearWaypoints { get; init; }

    /// <summary>
    /// Vertical distance (world units) the agent may sit above or below a point goal and still count as
    /// arrived. Paired with <see cref="AcceptRadius"/>: the arrival shortcut in
    /// <see cref="PathFollower.Tick(Vector3, Vector3, float, float)"/> needs the XZ distance within
    /// <see cref="AcceptRadius"/> AND the Y difference within this, so a goal on another floor or on a ledge falls through to the planner
    /// instead of reporting arrival on XZ proximity alone.
    /// <para>
    /// The default 0.8 is twice the engine's canonical climbable step (<c>MoveTuning.StepHeight</c>, 0.4),
    /// which also clears the 0.6 of rise a 45-degree max-slope hillside (<c>MoveTuning.MaxSlopeRadians</c>)
    /// gains across the default <see cref="AcceptRadius"/>, so ordinary ground variation beside the goal
    /// still reads as arrival. It sits far below both the 1.8 m shipped character capsule and the 4 m
    /// default dungeon floor pitch (<c>DungeonConfig.FloorHeightMeters</c>), so no floor separation can
    /// pass it, and below a typical hoppable rise, so a ledge goal still routes through the planner.
    /// </para>
    /// Set it to <see cref="float.PositiveInfinity"/> for a purely horizontal arrival check.
    /// </summary>
    public float VerticalAcceptTolerance { get; init; } = 0.8f;

    /// <summary>How far (world units) the goal may move from the position it was planned against before
    /// a replan is due. Measured in XZ, so a goal that changes floor also has to pass
    /// <see cref="GoalRetargetVerticalTolerance"/> to trigger a replan on height alone.</summary>
    public float GoalRetargetTolerance { get; init; } = 1.5f;

    /// <summary>
    /// How far (world units) the goal may move VERTICALLY from the height it was planned against before a
    /// replan is due: the vertical twin of <see cref="GoalRetargetTolerance"/>, checked alongside it rather
    /// than instead of it.
    /// <para>
    /// A goal taking a staircase moves straight up: same XZ, zero horizontal drift, so the horizontal trigger
    /// alone never fires and the follower keeps steering the route it planned to the old floor until some
    /// unrelated trigger (a corridor breach, a consumed path) happens to come along.
    /// </para>
    /// <para>
    /// The default 0.8 matches <see cref="VerticalAcceptTolerance"/>, so any height change big enough that the
    /// arrival check would no longer call the agent and the goal co-located is also big enough to replan for,
    /// while ordinary ground variation under a goal walking level ground is not.
    /// <see cref="ReplanCooldownSeconds"/> gates due replans while the route still has travel, so
    /// a goal that bobs vertically cannot spam it along a usable corridor.
    /// </para>
    /// Set it to <see cref="float.PositiveInfinity"/> for a purely horizontal retarget trigger.
    /// </summary>
    public float GoalRetargetVerticalTolerance { get; init; } = 0.8f;

    /// <summary>How far (world units) the agent may stray from the corridor segment leading to the
    /// active waypoint before a replan is due.</summary>
    public float CorridorTolerance { get; init; } = 2.5f;

    /// <summary>Minimum time (seconds) between replans, so a persistently unreachable goal or a jittery
    /// corridor breach does not spam the planner every tick. A previously nonterminal Complete route
    /// refreshes immediately on reaching its endpoint outside current region membership or after the
    /// point intent changes. A due replan is also immediate before an unlocked Drop locks. A fresh terminal
    /// result keeps the cooldown. Each tick queries at most once.</summary>
    public float ReplanCooldownSeconds { get; init; } = 0.5f;

    /// <summary>Search budget for each synchronous replan or fixed-quota region request.</summary>
    public PathQueryBudget Budget { get; init; } = PathQueryBudget.Default;

    /// <summary>
    /// Opts region following into fixed-quota planning. The default value is null and uses synchronous planning.
    /// Supply a live workspace pool for the follower's planner, prewarmed for at least the expansion and snap
    /// limits of <see cref="Budget"/>. The follower uses that planner's exact navigation space.
    /// </summary>
    /// <remarks>
    /// Point queries remain synchronous. Use synchronous planning with custom planners and profiles that
    /// decline requests. Keep the pool alive while its owners use it and reset each owner before dropping it.
    /// </remarks>
    public PathPlanningConfig? Planning { get; init; }

    /// <summary>Default tuning: a 0.6 unit accept radius paired with a 0.8 unit vertical tolerance, 1.5
    /// unit horizontal and 0.8 unit vertical goal-drift tolerances, a 2.5 unit corridor tolerance, a 0.5
    /// second replan cooldown, and <see cref="PathQueryBudget.Default"/>.</summary>
    public static PathFollowConfig Default { get; } = new();
}

/// <summary>
/// Per-agent steering state that turns a moving goal into a per-tick world-space direction, replanning
/// through an <see cref="IPathPlanner"/> only when it must: the stored path runs out, the goal drifts too
/// far from where it was planned, or the agent strays too far off the planned corridor. A game brain owns
/// one instance per agent and ticks every frame. The output feeds
/// <c>CharacterMovement.StepTowards</c>, possibly through a dynamic-avoidance pass first (see
/// <see cref="PathFollowOutput"/>). Not thread-safe: one agent, one thread.
/// </summary>
public sealed partial class PathFollower
{
    readonly IPathPlanner _planner;
    readonly PathFollowConfig _config;
    // Synchronous callers can omit it for XZ-only advancement.
    readonly NavRouteMap? _map;

    // Keep the route reference adjacent to the index and cooldown so the synchronous reset
    // can clear them with a paired store.
    PathPlanRequest? _request;
    NavPath? _path;
    int _index;
    float _cooldown;
    Vector2 _plannedGoalXz;
    // The goal's height at plan time, kept beside _plannedGoalXz rather than folded into it, so the two
    // drift triggers keep their own tolerances (a floor apart vertically is a much smaller number than a
    // floor apart horizontally).
    float _plannedGoalY;
    Vector2 _planOriginXz;

    /// <summary>Builds a follower over <paramref name="planner"/>, using <paramref name="config"/> or
    /// <see cref="PathFollowConfig.Default"/> when none is given.
    /// <para><paramref name="space"/> is the <see cref="NavSpace"/> the planner plans over, and is what lets
    /// the waypoint advance compare the agent's own layer
    /// (<see cref="NavSpace.LayerAt"/>) against the layer each <see cref="NavWaypoint"/> carries. Pass it for
    /// any multi-layer world: without it the advance is XZ-only, and the waypoint at the top of a stair link
    /// sits one cell from its lower partner in XZ, well inside <see cref="PathFollowConfig.AcceptRadius"/>, so
    /// the follower consumes it while the agent is still a floor below and skips the climb. With fixed-quota region
    /// planning, an omitted space resolves to the planner's space. For synchronous following, omitting
    /// the space uses XZ-only waypoint advancement. The space must be able
    /// to RESOLVE a layer from a position: grids with surface heights, or finite Y bands (every engine baker
    /// produces one of those). A multi-layer space of default <c>NavGrid.FromWalkable</c> grids has neither, so
    /// <see cref="NavSpace.LayerAt"/> answers 0 everywhere and the follower never advances past a layer-1
    /// waypoint. And <paramref name="space"/> resolves from the position handed to the tick, so
    /// pass the agent's GROUND position, not a capsule centre, or low overhead geometry flips the layer.</para></summary>
    /// <exception cref="ArgumentNullException">The planner is null.</exception>
    /// <exception cref="ArgumentException">Fixed-quota region planning requires a compatible engine planner and
    /// workspace pool, and the query budget must fit the pool. A supplied <paramref name="space"/> must be
    /// the exact instance used by the planner.</exception>
    /// <exception cref="ObjectDisposedException">The region planning pool is disposed.</exception>
    /// <exception cref="InvalidOperationException">Workspace validation overlaps another call into the pool.</exception>
    public PathFollower(IPathPlanner planner, PathFollowConfig? config = null, NavSpace? space = null)
        : this(planner, config, space is null ? null : new NavSpaceRouteMap(space))
    {
    }

    /// <summary>Follows routes over the map that the planner plans on.</summary>
    internal PathFollower(IPathPlanner planner, PathFollowConfig? config, NavRouteMap? map)
    {
        _planner = planner ?? throw new ArgumentNullException(nameof(planner));
        _config = config ?? PathFollowConfig.Default;
        _map = ResolvePlanningMap(map);
        if (_config.Planning?.Workspaces is LeasedPlanWorkspaces { Turns: not null } pool) (_turns, Turn) = (pool, new());
        UsesPlanning = _config.Planning is not null || _planner is IIncrementalRegionPathPlanner { AlwaysRequests: true };
    }

    /// <summary>
    /// The committed path the follower is currently steering along, for a consumer that wants to draw or
    /// log the corridor an agent is actually following, or <see langword="null"/> when it is following
    /// none. It is <see langword="null"/> before the first tick plans, after
    /// <see cref="Reset"/>, once the goal is reached (<see cref="PathFollowState.Arrived"/>), while the
    /// goal is <see cref="PathFollowState.Unreachable"/> (the planner found no route), and for the
    /// gap after a fully consumed <see cref="NavPathStatus.Partial"/> path. Point following clears the
    /// exhausted Partial path and steers at the raw goal (<see cref="PathFollowState.Following"/>) for one
    /// tick, then waits at zero motion if the next query is deferred. This property is
    /// <see langword="null"/> while a region request is pending. While a replan is due and still gated
    /// by <see cref="PathFollowConfig.ReplanCooldownSeconds"/>, this
    /// stays the previously committed path, so the reader always sees the route the agent is steering on,
    /// never a re-run of the planner. Reading it is allocation-free and never invokes the planner. The
    /// returned <see cref="NavPath"/> comes from the synchronous planner or an adopted region request, and
    /// its <see cref="NavPath.Waypoints"/> is a read-only view that cannot be downcast to mutable storage
    /// (guaranteed by the <see cref="NavPath"/> constructor), so this is a read-only view with no path
    /// back into the follower's state. When non-null it always carries at least one waypoint and
    /// <see cref="ActiveWaypointIndex"/> is a valid index into its <see cref="NavPath.Waypoints"/>.
    /// </summary>
    public NavPath? ActivePath =>
        _path is { Status: not NavPathStatus.Unreachable, Waypoints.Count: > 0 } && _index < _path.Waypoints.Count ? _path : null;

    /// <summary>
    /// Index into <see cref="ActivePath"/>'s <see cref="NavPath.Waypoints"/> of the waypoint
    /// the follower is currently steering toward, so <c>Waypoints[ActiveWaypointIndex]</c> onward is
    /// the corridor still ahead of the agent and everything before it is already consumed. It advances as
    /// waypoints are reached and resets to zero on each replan. Zero, and not meaningful, whenever
    /// <see cref="ActivePath"/> is <see langword="null"/>.
    /// </summary>
    public int ActiveWaypointIndex => ActivePath is null ? 0 : _index;

    /// <summary>
    /// An active Drop drains cooldown but retains its immutable endpoints until CompleteDrop or Reset,
    /// before arrival, proximity, goal drift or corridor checks. Otherwise advances toward <paramref name="goal"/> from
    /// <paramref name="position"/>, replanning through the <see cref="IPathPlanner"/> as needed. Position
    /// and goal are world space. Steering and every distance measure work in XZ. Y is read by the arrival
    /// check in step 2, the planned point intent, and, when the follower was given a <see cref="NavSpace"/>,
    /// to resolve which layer the agent is standing on for waypoint advance. In order, each tick:
    /// <list type="number">
    /// <item>Drains the replan cooldown by <paramref name="dt"/>.</item>
    /// <item>Returns <see cref="PathFollowState.Arrived"/> immediately if already within
    /// <see cref="PathFollowConfig.AcceptRadius"/> of the goal in XZ AND within
    /// <see cref="PathFollowConfig.VerticalAcceptTolerance"/> of it in Y with no pending Drop, clearing any stored path. A goal
    /// that clears the XZ radius but not the vertical tolerance (another floor, a ledge) falls through to
    /// the steps below instead, so the layer-aware planner is the one that decides how to reach it.</item>
    /// <item>Advances reached waypoints of an existing Complete route under the configured radius and
    /// layer checks. A reached terminal returns <see cref="PathFollowState.Arrived"/> only when the
    /// queried point intent still matches the current goal in X, Y and Z. This preserves completion at
    /// a planner-selected snapped endpoint. Otherwise the obsolete terminal makes a replan due, even
    /// for drift below the retarget tolerances. Supported acknowledgement of a final Complete Drop
    /// preserves this terminal witness after its marker is consumed. A replan is also due with no stored path, a fully consumed
    /// path, goal drift past <see cref="PathFollowConfig.GoalRetargetTolerance"/> in XZ or past
    /// <see cref="PathFollowConfig.GoalRetargetVerticalTolerance"/> in Y from where it was planned, or
    /// agent drift past <see cref="PathFollowConfig.CorridorTolerance"/> from the corridor segment
    /// leading to the active waypoint.</item>
    /// <item>Replans when due and the cooldown has fully drained, or immediately for a previously useful
    /// Complete route at its obsolete terminal, then resets the cooldown. A due replan is also immediate when
    /// this tick's waypoint advance would make an unlocked Drop active, so its lock starts from the current
    /// route. A Drop next on the refreshed route locks in that tick. Each tick queries at most once.
    /// A fresh result already terminal when queried keeps the ordinary cooldown after consumption.</item>
    /// <item>Returns <see cref="PathFollowState.WaitingForPath"/> at zero motion when a query is deferred
    /// after route consumption or changing a failed point intent. Returns <see cref="PathFollowState.Unreachable"/>
    /// when the current point query reported no usable route. The cooldown throttles retries.</item>
    /// <item>Advances past every waypoint already within <see cref="PathFollowConfig.AcceptRadius"/> AND, when
    /// the follower was given a <see cref="NavSpace"/>, on the same layer as the agent
    /// (<see cref="NavSpace.LayerAt"/>). A waypoint on another layer is one the agent has to climb to, which
    /// XZ proximity cannot witness, so the follower keeps steering at it until the agent actually gets there.
    /// With <see cref="PathFollowConfig.ConsumePassedCollinearWaypoints"/> it also advances past a collinear
    /// pass-through waypoint the agent has already passed. If that consumes the whole path: a
    /// <see cref="NavPathStatus.Complete"/> path means the queried current point intent is reached
    /// (<see cref="PathFollowState.Arrived"/>).
    /// A <see cref="NavPathStatus.Partial"/> path clears itself and steers straight at the raw goal for this one
    /// tick, until the next tick's replan (once the cooldown allows) picks up a fresh route.</item>
    /// <item>Otherwise steers at the new active waypoint. If that waypoint is a
    /// <see cref="NavWaypointKind.Hop"/> landing, ground steering is suspended instead: the tick returns
    /// <see cref="PathFollowState.Hopping"/> with <see cref="PathFollowOutput.WorldDir"/> zero and both hop
    /// endpoints (<see cref="PathFollowOutput.HopStart"/> to <see cref="PathFollowOutput.ActiveWaypoint"/>)
    /// so the consumer drives its own lunge, and re-emits every tick until step 6 advances past the
    /// landing.</item>
    /// </list>
    /// </summary>
    /// <param name="position">Current world position of the agent.</param>
    /// <param name="goal">Current world position of the goal. May move from tick to tick.</param>
    /// <param name="agentRadius">Agent radius passed through to the planner on a replan.</param>
    /// <param name="dt">Timestep in seconds.</param>
    /// <returns>The steering result for this tick.</returns>
    public PathFollowOutput Tick(Vector3 position, Vector3 goal, float agentRadius, float dt)
        => TickCore(position, goal, agentRadius, dt, region: null);

    /// <summary>Clears all stored path state, including an active Drop (path, index, cooldown, plan origin and goal, height
    /// included), as if this follower had just been constructed. Any pending region request is cancelled first. The next tick plans fresh
    /// with no cooldown wait.</summary>
    /// <exception cref="InvalidOperationException">The follower still holds a request and another call already
    /// holds its workspace pool's guard when the reset enters the pool to clear it. This includes a completed
    /// result awaiting adoption and a cancelled request the follower has yet to clear.</exception>
    public void Reset()
    {
        CancelPlanning();
        ResetState();
    }

    // The hold of a route on a path world ends with the route.
    void LeaveRoute()
    {
        _path?.LetGo();
        _path = null;
        _index = 0;
    }

    void ResetState()
    {
        LeaveRoute();
        _cooldown = 0f;
        _plannedGoalXz = Vector2.Zero;
        _plannedGoalY = 0f;
        _planOriginXz = Vector2.Zero;
        _followingRegion = false;
        _freshRegionTerminal = false;
        EndDrop();
    }

    /// <summary>Point-to-segment distance from <paramref name="posXz"/> to the corridor leading to the
    /// active waypoint: from the previous waypoint (or <see cref="_planOriginXz"/> when the active
    /// waypoint is index 0) to the active waypoint itself. Only called when <see cref="_path"/> is known
    /// non-null with at least one unconsumed waypoint (short-circuited by the earlier checks in
    /// <see cref="TickCore"/>).</summary>
    float DistanceToActiveCorridor(Vector2 posXz)
    {
        IReadOnlyList<NavWaypoint> waypoints = _path!.Waypoints;
        Vector2 active = waypoints[_index].Position;
        Vector2 previous = _index == 0 ? _planOriginXz : waypoints[_index - 1].Position;
        return DistancePointToSegment(posXz, previous, active);
    }

    static float DistancePointToSegment(Vector2 point, Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a;
        float lengthSquared = ab.LengthSquared();
        if (lengthSquared <= 0f)
        {
            return Vector2.Distance(point, a);
        }

        float t = Math.Clamp(Vector2.Dot(point - a, ab) / lengthSquared, 0f, 1f);
        Vector2 closest = a + ab * t;
        return Vector2.Distance(point, closest);
    }
}
