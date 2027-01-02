using System;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Navigation;
using static KhaozEngine.Movement.RangeApproachCore;

namespace KhaozEngine.Movement;

/// <summary>Per-body ground steering to observed exact shape range. Call Reset for target replacement,
/// teleport or manual cancellation. Target translation uses the follower's drift and cooldown policy.</summary>
public sealed partial class MoveToRange
{
    private readonly GroundNavigation? _navigation;
    private ContactDropFollower? _drop;
    private readonly PathFollower _follower;
    private readonly IStraighteningPlanner? _straightener;
    private readonly Func<Vector3, Vector3, bool> _allowsSegment;
    private readonly StepAdmission _admits;
    private readonly Func<bool> _leadsToGoal;
    private readonly RouteApproachOptions _options;

    /// <summary>Uses the navigation profile's guarded planner and segment admission with default approach options.</summary>
    /// <exception cref="ArgumentException">Fixed-quota planning requires a profile that supports requests and a
    /// compatible workspace pool sized for the query budget.</exception>
    /// <exception cref="ObjectDisposedException">The planning pool is disposed.</exception>
    /// <exception cref="InvalidOperationException">Workspace validation overlaps another call into the pool.</exception>
    public MoveToRange(GroundNavigation navigation, PathFollowConfig? follow = null)
        : this(navigation, follow, RouteApproachOptions.Default)
    {
    }

    /// <summary>Route following with opt-in <paramref name="options"/>.</summary>
    /// <exception cref="ArgumentException"><see cref="RouteApproachOptions.SteerWhileSwimming"/> is set and the
    /// profile is not <see cref="GroundNavigation.Aquatic"/>, or fixed-quota planning was supplied with a profile
    /// or pool that cannot serve the request. The query budget must fit the pool.</exception>
    /// <exception cref="ObjectDisposedException">The planning pool is disposed.</exception>
    /// <exception cref="InvalidOperationException">Workspace validation overlaps another call into the pool.</exception>
    public MoveToRange(GroundNavigation navigation, PathFollowConfig? follow, RouteApproachOptions options)
        : this(CreatePlanner(navigation, options),
            navigation.Map.Routes, navigation.AllowsSegment, follow, options, navigation)
    {
        if (options.SteerWhileSwimming && !navigation.Aquatic)
            throw new ArgumentException("Steering swimmers needs an aquatic profile.", nameof(options));
    }

    // Friend tests give their own planner and segment admission.
    internal MoveToRange(IRegionPathPlanner planner, NavSpace space,
        Func<Vector3, Vector3, bool> allowsSegment, PathFollowConfig? follow = null)
        : this(planner, space, allowsSegment, follow, RouteApproachOptions.Default)
    {
    }

    internal MoveToRange(IRegionPathPlanner planner, NavSpace space,
        Func<Vector3, Vector3, bool> allowsSegment, PathFollowConfig? follow, RouteApproachOptions options)
        : this(planner, new NavSpaceRouteMap(space ?? throw new ArgumentNullException(nameof(space))), allowsSegment,
            follow, options, navigation: null)
    {
    }

    private static IRegionPathPlanner CreatePlanner(GroundNavigation? navigation, RouteApproachOptions? options)
    {
        ArgumentNullException.ThrowIfNull(navigation);
        bool waits = navigation.Map.CanWait && options is { GoesWithoutMissingBlocks: false };
        // A straightening mover owns its planner, which holds the one-time fallback of this body.
        return waits || options is { StraightenRoutes: true }
            ? new GroundPlanner(navigation, options!.StraightenRoutes, waits ? MissingBlocks.Wait : MissingBlocks.Close)
            : navigation.Planner;
    }

    private MoveToRange(IRegionPathPlanner planner, NavRouteMap map,
        Func<Vector3, Vector3, bool> allowsSegment, PathFollowConfig? follow, RouteApproachOptions options,
        GroundNavigation? navigation)
    {
        ArgumentNullException.ThrowIfNull(planner);
        _allowsSegment = allowsSegment ?? throw new ArgumentNullException(nameof(allowsSegment));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _retrySeconds = (follow ?? PathFollowConfig.Default).ReplanCooldownSeconds;
        _navigation = navigation;
        _straightener = options.StraightenRoutes ? planner as IStraighteningPlanner : null;
        // The follower validates the planning pairing. Nothing sized by the options is allocated before it accepts.
        _follower = new PathFollower(planner,
            StrictConfig(follow ?? PathFollowConfig.Default, options.CarryThroughStraightRuns), map) { Walks = _allowsSegment };
        if (options.Stall is { } stall) _stallRing = new RangeProgressRing(stall.WindowTicks);
        if (navigation is { Map.CanWait: true }) _progress = new WaypointProgress();
        _admits = AllowsStep;
        _leadsToGoal = () => _follower.LeadsTo(_goal!);
    }

    /// <summary>Returns bounded requested input without writing the supplied state or stepping the world.
    /// Input validation and current reach evaluation run before status selection. Suspended takes precedence over
    /// InRange for airborne or committed bodies, and for a settling swimmer under
    /// <see cref="RouteApproachOptions.SteerWhileSwimming"/>. InRange witnesses the current supplied capsule, never a
    /// waypoint or a predicted destination. Range uses no tolerance. A certified Drop owns its airborne
    /// traversal and completes only on actual supported arrival. Supported preparation reconsiders membership
    /// and due goal drift before issuing departure. Blocked comes from ground stall or a known
    /// live Drop obstruction. Unavailable evidence never proves an unreachable edge. Disposing the planning pool
    /// cancels leased and queued requests. Completed routes awaiting adoption remain available.</summary>
    /// <exception cref="ObjectDisposedException">This tick needs to begin a region request and its pool is disposed.</exception>
    /// <exception cref="InvalidOperationException">A request call overlaps another call into the pool.</exception>
    public RangeSteering Tick(in MoveState body, in MoveTuning tuning, in ReachTarget target,
        float range, bool run, float dt, GroundMoveContext context)
        => TickCore(body, tuning, target, range, run, dt, context, null);

    /// <summary>Predicts Contact Drops through the exact player command from <paramref name="input"/>.
    /// Submit <see cref="PlayerPathInput.Command"/> using that same value and the returned steering.
    /// The overload without player input retains world-space NPC prediction.</summary>
    /// <exception cref="ObjectDisposedException">This tick needs to begin a region request and its pool is disposed.</exception>
    /// <exception cref="InvalidOperationException">A request call overlaps another call into the pool.</exception>
    public RangeSteering Tick(in MoveState body, in MoveTuning tuning, in ReachTarget target,
        float range, bool run, float dt, GroundMoveContext context, PlayerPathInput input)
        => TickCore(body, tuning, target, range, run, dt, context, input);

    RangeSteering TickCore<TPlanning>(in MoveState body, in MoveTuning tuning, in ReachTarget target,
        float range, bool run, float dt, GroundMoveContext context, PlayerPathInput? playerInput) where TPlanning : struct
    {
        ArgumentNullException.ThrowIfNull(context);
        context.ValidateTuning(tuning);
        _navigation?.Validate(context.ResolvedBinding);
        ValidateBody(body);
        if (!float.IsFinite(dt) || dt <= 0f) throw new ArgumentOutOfRangeException(nameof(dt));
        MovementBody shape = Body(body, tuning);
        bool within = ReachGeometry.Within(shape, target, range);
        bool swims = _options.SteerWhileSwimming && body.Swimming;
        float followerDt = dt;
        if (_drop is not null)
        {
            // Spend this tick once, including suspended flight and supported completion.
            _follower.AdvanceDropTime(dt);
            followerDt = 0f;
        }
        if ((!body.Grounded && !swims && _drop is null) || body.Commitment.IsActive || body.JumpBufferRemaining > 0)
            return Hold(RangeMoveStatus.Suspended);
        if (swims && Settling(body, tuning, context)) return Hold(RangeMoveStatus.Suspended);
        NavGoalRegion goal = Goal<TPlanning>(tuning, target, range);
        if (!body.Grounded && !swims && _drop is null) return Hold(RangeMoveStatus.Suspended);
        if (_drop is not null && _stalled) return Hold(RangeMoveStatus.Blocked) with { DropRefusal = _drop.Refusal };
        bool preparingDrop = _drop is { Preparing: true } && body.Grounded && !body.Swimming;
        if (_drop is not null && !preparingDrop &&
            TickDrop<TPlanning>(body, tuning, run, dt, context, playerInput, out RangeSteering dropping)) return dropping;
        if (within && !preparingDrop)
        {
            if (typeof(TPlanning) == typeof(PathFollower.IncrementalPlanning)) _follower.CancelPlanning();
            _wayBack = null;
            ClearStall();
            return Hold(RangeMoveStatus.InRange);
        }

        if (_stalled) return Hold(RangeMoveStatus.Blocked);
        Vector3 feet = Feet(body, tuning);
        PathFollowOutput route = preparingDrop
            ? PrepareDrop<TPlanning>(feet, goal, tuning.CapsuleRadius)
            : _follower.TickRegion<TPlanning>(feet, goal, tuning.CapsuleRadius, followerDt);
        // A body that may not leave for its goal asks once, and a tick can bring the answer as well.
        for (bool asked = false; route.State == PathFollowState.Dropping; asked = true)
        {
            if (_navigation is null || _navigation.MaxDropMetres == 0 || route.DropTraversal is not { } traversal)
                return Hold(RangeMoveStatus.UnsupportedTransition);
            NavWorldDrop? pieces = _follower.WorldDrop;
            if (_drop is { Runs: true } && _drop.Traversal == traversal) _drop.GoOnOver(pieces);
            else if (_drop is null || _drop.Traversal != traversal || _drop.Pieces != pieces)
                _drop = new(_navigation, traversal, pieces) { LeadsToGoal = _leadsToGoal };
            if (TickDrop<TPlanning>(body, tuning, run, dt, context, playerInput, out dropping)) return dropping;
            if (asked || _drop is not { MustAsk: true }) return Counted(body, Hold(RangeMoveStatus.Following));
            preparingDrop = true;
            route = PrepareDrop<TPlanning>(feet, goal, tuning.CapsuleRadius);
        }
        if (preparingDrop)
        {
            if (typeof(TPlanning) != typeof(PathFollower.IncrementalPlanning) || !PlanningPending) ClearStall();
            if (within) return Hold(RangeMoveStatus.InRange);
        }
        if (route.State == PathFollowState.Hopping) return Hold(RangeMoveStatus.UnsupportedTransition);
        if (route.State == PathFollowState.WaitingForPath)
            return typeof(TPlanning) == typeof(PathFollower.IncrementalPlanning) && PlanningPending
                ? Hold(RangeMoveStatus.WaitingForPath) : Counted(body, Hold(RangeMoveStatus.WaitingForPath));
        if (route.State == PathFollowState.Unreachable) return Hold(RangeMoveStatus.Unreachable);
        if (route.State != PathFollowState.Following) return Counted(body, Hold(RangeMoveStatus.Following));

        if (_wayBack is { } back && back.Passed != _follower.WaypointsPassed) _wayBack = null;
        if (WaitsToRetry(dt, out Refusal? retry)) return Hold(RangeMoveStatus.Unreachable);
        float bound = _options.SteerWhileSwimming
            ? SwimPace.Bound(body, tuning, run, dt, context)
            : TravelBound(body, tuning, run, dt, context);
        if (bound == 0f) return Hold(RangeMoveStatus.Following);
        if (retry is { } denied && Vector3.Distance(feet, denied.Feet) > WaypointProgress.LeastPartOfAStep * bound)
            retry = null;
        if (retry is null && _follower.ActivePath?.Status == NavPathStatus.Complete &&
            TryApproach(body, tuning, target, range, run, dt, context, bound, out Vector2 approach))
            return Steered<TPlanning>(body, dt, bound, new RangeSteering(approach, RangeMoveStatus.Following));

        Vector2 toward = route.ActiveWaypoint;
        Vector3? stand = ReturnStand(feet, retry, ref toward);
        if (stand is not null || retry is not null || !TryCarry(body, tuning, run, dt, context, toward, bound, out Vector2 command))
        {
            Vector2 offset = toward - new Vector2(body.Position.X, body.Position.Z);
            command = BoundedDirection(offset, bound);
        }
        MoveState predicted = command == Vector2.Zero ? body : context.Step(body, command, run, dt, tuning);
        Vector3 to = Feet(predicted, tuning);
        bool allowed = stand is null && command != Vector2.Zero && CanStand(predicted) &&
            _allowsSegment(feet, to) && CanLand(predicted, tuning, context);
        if (!allowed || (_wayBack is not null && !Gains(feet, to, route.ActiveWaypoint, bound * command.Length())))
        {
            if (retry is null && !allowed && WaitsForGround(body, predicted, tuning)) return Hold(RangeMoveStatus.WaitingForPath);
            // The refusal can be the answer of a map that the route was not found on, so the next tick decides. Where the
            // body itself cannot go, no map makes a difference.
            if (!allowed && _follower.ActivePath is { IsOnTheSameMap: false } && CanStand(predicted) && CanLand(predicted, tuning, context))
                return Hold(RangeMoveStatus.Following);
            if (WayBack<TPlanning>(body, tuning, target, range, run, dt, context, feet, bound, toward,
                command, predicted, allowed, retry, stand) is { } steering) return steering;
            if (!allowed)
            {
                RangeSteering held = Steered<TPlanning>(body, dt, bound, Hold(RangeMoveStatus.Following));
                if (command != Vector2.Zero) FallBackToRawRoute<TPlanning>();
                return held;
            }
        }
        command = StopAtRange(body, tuning, target, range, run, dt, context, command, predicted, _admits);
        return Steered<TPlanning>(body, dt, bound, new RangeSteering(command, RangeMoveStatus.Following));
    }

    /// <summary>Clears the route, shape snapshot, replan cooldown, stall window and latched block, and cancels a
    /// pending planning request.</summary>
    /// <exception cref="InvalidOperationException">The mover still holds a request and another call already
    /// holds its workspace pool's guard when the reset enters the pool to clear it. This includes a completed
    /// result awaiting adoption and a cancelled request the mover has yet to clear.</exception>
    public void Reset()
    {
        _follower.Reset();
        ClearRouteGoal();
    }

    private void ClearRouteGoal()
    {
        _drop = null;
        _goal = null;
        _wayBack = null;
        ClearStall();
    }

    private static RangeSteering Hold(RangeMoveStatus status) => new(Vector2.Zero, status);

    // A swimmer settles until the medium at its feet is water and its feet lie in the band Resolve accepts around its
    // float line, as an airborne body lands before it is steered.
    private static bool Settling(in MoveState body, in MoveTuning tuning, GroundMoveContext context)
    {
        var sample = context.SampleWaterForPacing(body, tuning);
        if (!sample.Medium.InWater || tuning.Controller == MovementControllerKind.Contact && !sample.Swimming) return true;
        float floatLine = sample.Medium.WaterSurfaceY - tuning.SwimSurfaceSubmersionFraction * (2f * tuning.CapsuleHalfHeight);
        double band = Math.Max(tuning.StepHeight, GroundTraversalProbe.ArrivalTolerance);
        return !(Math.Abs((double)sample.FeetY - floatLine) <= band);
    }

    private static PathFollowConfig StrictConfig(PathFollowConfig follow, bool carry)
    {
        static void Nonnegative(float value)
        {
            if (!float.IsFinite(value) || value < 0f)
                throw new ArgumentOutOfRangeException(nameof(follow), "Follower controls must be finite and nonnegative.");
        }
        Nonnegative(follow.AcceptRadius);
        Nonnegative(follow.GoalRetargetTolerance);
        Nonnegative(follow.CorridorTolerance);
        Nonnegative(follow.ReplanCooldownSeconds);
        if (!float.IsPositiveInfinity(follow.VerticalAcceptTolerance)) Nonnegative(follow.VerticalAcceptTolerance);
        if (!float.IsPositiveInfinity(follow.GoalRetargetVerticalTolerance)) Nonnegative(follow.GoalRetargetVerticalTolerance);
        return new PathFollowConfig
        {
            // Physical cell edges must survive the general follower's broad point tolerance.
            AcceptRadius = MathF.Min(follow.AcceptRadius, 0.00001f),
            ConsumePassedCollinearWaypoints = carry || follow.ConsumePassedCollinearWaypoints,
            VerticalAcceptTolerance = follow.VerticalAcceptTolerance,
            GoalRetargetTolerance = follow.GoalRetargetTolerance,
            GoalRetargetVerticalTolerance = follow.GoalRetargetVerticalTolerance,
            CorridorTolerance = follow.CorridorTolerance,
            ReplanCooldownSeconds = follow.ReplanCooldownSeconds,
            Budget = follow.Budget,
            Planning = follow.Planning,
        };
    }
}
