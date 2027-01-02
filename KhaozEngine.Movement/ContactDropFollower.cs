using System;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Navigation;
using static KhaozEngine.Movement.RangeApproachCore;

namespace KhaozEngine.Movement;

/// <summary>One body's execution of a named baked Drop. The host still advances the real controller.
/// Launch preview proves the actual body and controls, never an alternative edge or a predicted arrival.</summary>
internal sealed class ContactDropFollower(GroundNavigation navigation, NavDropTraversal traversal, NavWorldDrop? pieces = null)
{
    readonly ContactTerrainDropFollower? _terrain = LeadsDownASlope(navigation, traversal, pieces)
        ? new(navigation, traversal, pieces) : null;
    enum Phase { Align, Launch, Falling, Landed }
    Phase _phase;
    NavDropFootprint? _corridor;
    ContactDropExecutionBasis? _execution;
    bool _interrupted, _paused, _mustAsk;
    float _highest = traversal.StartFeet.Y;

    /// <summary>Whether the body runs for the edge and is still on the ground. A new route that leads over the same edge
    /// first does not turn it round.</summary>
    internal bool Runs => _terrain is null && _phase == Phase.Launch && (_execution is not null || _paused) && !_interrupted;
    internal bool Preparing => _terrain?.Preparing ?? _phase is Phase.Align or Phase.Launch;
    internal ContactDropRuntimeRefusal Refusal => _terrain?.Refusal ?? ContactDropRuntimeRefusal.None;
    internal NavDropTraversal Traversal => traversal;
    /// <summary>The blocks of a path world that this body runs and falls on, which belong to one route.</summary>
    internal NavWorldDrop? Pieces => pieces;

    /// <summary>Whether the route leads to the goal as it is now. It is asked before the command from which nobody can turn
    /// back, off an edge or onto a slope.</summary>
    internal Func<bool>? LeadsToGoal
    {
        get;
        init
        {
            field = value;
            if (_terrain is not null) _terrain.LeadsToGoal = value;
        }
    }

    /// <summary>Whether the last tick stopped before that command, because the route does not lead there any more.</summary>
    internal bool MustAsk => _terrain?.MustAsk ?? _mustAsk;

    /// <summary>Goes on with the run on the blocks of a new route over the same edge.</summary>
    internal void GoOnOver(NavWorldDrop? same) => pieces = same;

    /// <summary>Stops a run while nobody knows yet whether it still leads to the goal. It goes on from where the body stands.</summary>
    internal void Pause()
    {
        if (!Runs) return;
        _paused = true;
        _execution = null;
        _corridor = null;
    }

    internal RangeSteering Tick(in MoveState body, in MoveTuning tuning, bool run, float dt,
        GroundMoveContext context, PlayerPathInput? playerInput, out bool complete, out bool replan)
    {
        if (_terrain is not null && pieces is null)
            return _terrain.Tick(body, tuning, run, dt, context, playerInput, out complete, out replan);
        try
        {
            RangeSteering steering = _terrain is null
                ? Step(body, tuning, run, dt, context, playerInput, out complete, out replan)
                : _terrain.Tick(body, tuning, run, dt, context, playerInput, out complete, out replan);
            if (steering.Status is RangeMoveStatus.Blocked or RangeMoveStatus.Dropping && pieces is { IsLost: true })
            {
                // A dead path world is no obstacle, and no way down. Planning a route on the ground is what tells the host.
                replan = body.Grounded && !body.Swimming;
                steering = Hold(replan ? RangeMoveStatus.Following : RangeMoveStatus.Suspended);
            }
            return steering;
        }
        finally
        {
            // Without a proof the body stays, and may do so for ever. One on its way needs its landing after an exception too.
            if (!(_terrain?.IsProved ?? _execution is not null)) pieces?.LetGo();
        }
    }

    RangeSteering Step(in MoveState body, in MoveTuning tuning, bool run, float dt,
        GroundMoveContext context, PlayerPathInput? playerInput, out bool complete, out bool replan)
    {
        complete = replan = _mustAsk = false;
        Vector3 feet = Feet(body, tuning);
        if (_execution is not null &&
            (!_execution.Matches(body, run, dt, context.NavigationFrame) || !KeepsItsHold(pieces, body))) _interrupted = true;
        if (_interrupted)
        {
            replan = body.Grounded && !body.Swimming;
            return Hold(replan ? RangeMoveStatus.Following : RangeMoveStatus.Suspended);
        }
        // A push can move a rooted body away again until its run begins.
        if (_execution is null && !_paused)
        {
            if (!body.Grounded || body.Swimming) return Hold(RangeMoveStatus.Suspended);
            if (!GroundTraversalProbe.Near(feet, traversal.StartFeet))
            {
                float bound = TravelBound(body, tuning, run, dt, context);
                if (bound == 0) return Hold(RangeMoveStatus.Following);
                Vector2 input = BoundedDirection(new(traversal.StartFeet.X - feet.X, traversal.StartFeet.Z - feet.Z), bound);
                var aligned = Predict(body, input, run, dt, tuning, context, playerInput: playerInput);
                bool steps = Accepted(aligned, tuning, context) && Supported(aligned);
                if (steps && navigation.AllowsSegment(feet, AbsoluteFeet(aligned, tuning)))
                    return new(input, RangeMoveStatus.Following);
                // Something pushed the body to an edge, and from there a route of its own leads back.
                if (steps && navigation.Map.WayBack(feet) is not null)
                {
                    replan = true;
                    return Hold(RangeMoveStatus.Following);
                }
                // The refusal can be the answer of a map that the route was not found on, and is no obstacle then.
                return Hold(steps && pieces is { IsOnTheSameMap: false }
                    ? RangeMoveStatus.WaitingForPath : Status(aligned, RangeMoveStatus.Following));
            }
            _phase = Phase.Launch;
        }

        if (_corridor is null)
        {
            if (!body.Grounded || body.Swimming) return Hold(RangeMoveStatus.Suspended);
            if (body.SpeedScale == 0 || (run ? tuning.RunSpeed : tuning.WalkSpeed) == 0)
                return Hold(RangeMoveStatus.Following);
            // Here the body can still wait. The run for the edge either goes as the preview says or is given up, so this
            // hold ends by itself, which that of a body that only stands at an edge would not.
            if (pieces is not null && !pieces.TakeHold())
            {
                _phase = Phase.Align;
                _paused = false;
                return Hold(RangeMoveStatus.WaitingForPath);
            }
            var previewBasis = new ContactDropPredictionBasis();
            RangeMoveStatus preview = ContactDropPreview.Prove(navigation, traversal, body, tuning, run, dt, context, previewBasis, playerInput, pieces, resumes: _paused);
            if (_paused && preview == RangeMoveStatus.Blocked)
            {
                replan = true;
                return Hold(RangeMoveStatus.Following);
            }
            if (preview != RangeMoveStatus.Dropping) return Hold(preview);
            _paused = false;
            _execution = new(previewBasis, run, dt, context.NavigationFrame);
            _corridor = new(tuning, traversal.StartFeet, traversal.LandingFeet, navigation.MaxDropMetres);
            if (pieces is null && !_corridor.Certify(navigation.Footprint)) return Hold(RangeMoveStatus.Blocked);
        }

        if (!_corridor.Contains(feet) || (double)_highest - feet.Y > navigation.MaxDropMetres)
        {
            replan = body.Grounded && !body.Swimming;
            return Hold(replan ? RangeMoveStatus.Following : RangeMoveStatus.Blocked);
        }
        if (!body.Grounded) _phase = Phase.Falling;
        if (body.Grounded && !body.Swimming)
        {
            if (GroundTraversalProbe.Near(feet, traversal.LandingFeet) && Target(feet))
            {
                // Completion is witnessed from the supplied body and a real supported Hold at that body.
                var held = Predict(body, Vector2.Zero, run, dt, tuning, context, _corridor, playerInput: playerInput);
                if (Accepted(held, tuning, context) && Supported(held) && Target(AbsoluteFeet(held, tuning)) &&
                    GroundTraversalProbe.Near(AbsoluteFeet(held, tuning), traversal.LandingFeet))
                {
                    _phase = Phase.Landed;
                    complete = true;
                    return Hold(RangeMoveStatus.Following);
                }
                return Hold(Status(held, RangeMoveStatus.Blocked));
            }
            if (_phase == Phase.Falling || feet.Y < traversal.StartFeet.Y - tuning.StepHeight)
            {
                // A real unexpected support is the only valid origin for the next route.
                if (!Target(feet))
                {
                    replan = true;
                    return Hold(RangeMoveStatus.Following);
                }
            }
            _highest = MathF.Max(_highest, feet.Y);
        }
        else if (body.Swimming) return Hold(RangeMoveStatus.Suspended);

        var sample = context.SampleWaterForPacing(body, tuning, out float landScale);
        if (sample.Swimming) return Hold(RangeMoveStatus.Suspended);
        Vector2 command = ContactDropControl.Input(body, traversal.LandingFeet, tuning, run, landScale, dt);
        var stepBasis = new ContactDropPredictionBasis();
        var next = Predict(body, command, run, dt, tuning, context, _corridor, stepBasis, playerInput);
        if (next.Outcome == MovementStepOutcome.Advanced && !_execution!.SameEnvironment(stepBasis))
        {
            _interrupted = true;
            replan = body.Grounded && !body.Swimming;
            return Hold(replan ? RangeMoveStatus.Following : RangeMoveStatus.Suspended);
        }
        if (!Accepted(next, tuning, context) || !_corridor.Contains(AbsoluteFeet(next, tuning)) ||
            (double)_highest - AbsoluteFeet(next, tuning).Y > navigation.MaxDropMetres ||
            next.ContactFirstAirLandingFeet is { } first && !Target(first + next.State.Frame.PhysicsOrigin))
            return Hold(Status(next, RangeMoveStatus.Blocked));
        bool leaves = !next.State.State.Grounded || next.ContactFirstAirLandingFeet is not null;
        if (leaves && _phase == Phase.Launch && LeadsToGoal?.Invoke() == false)
        {
            _mustAsk = true;
            return Hold(RangeMoveStatus.WaitingForPath);
        }
        _execution!.Expect(next);
        if (leaves) _phase = Phase.Falling;
        return new(command, RangeMoveStatus.Dropping);
    }

    // Another action on the ground ends the hold and can leave the body just as it was. Its run then goes on while the route
    // is current. In the air only the end of the world takes a hold away.
    internal static bool KeepsItsHold(NavWorldDrop? pieces, in MoveState body)
        => pieces is null || pieces.IsHeld || (body is { Grounded: true, Swimming: false } && pieces.TakeHold());

    static bool LeadsDownASlope(GroundNavigation navigation, NavDropTraversal traversal, NavWorldDrop? pieces)
        => pieces is null ? navigation.Terrain?.Route(traversal.Link) == ContactDropRoute.Terrain : pieces.Descent is not null;

    bool Target(Vector3 feet) => ContactDropPreview.Target(navigation, traversal, pieces, feet);

    internal static MovementStepResult Predict(in MoveState body, Vector2 input, bool run, float dt,
        in MoveTuning tuning, GroundMoveContext context, NavDropFootprint? corridor = null,
        ContactDropPredictionBasis? basis = null, PlayerPathInput? playerInput = null)
    {
        var frame = context.NavigationFrame;
        return context.PredictContactStep(new(body with { Position = body.Position - frame.PhysicsOrigin }, frame, null),
            input, run, dt, tuning, basis ?? new ContactDropPredictionBasis(), corridor, playerInput);
    }

    internal static Vector3 AbsoluteFeet(in MovementStepResult result, in MoveTuning tuning)
        => result.State.State.Position + result.State.Frame.PhysicsOrigin - Vector3.UnitY * tuning.CapsuleHalfHeight;

    internal static bool Accepted(in MovementStepResult result, in MoveTuning tuning, GroundMoveContext context)
    {
        MoveState state = result.State.State;
        return result.Outcome == MovementStepOutcome.Advanced && result.State.Frame == context.NavigationFrame &&
            !state.Swimming && !state.Commitment.IsActive && state.JumpBufferRemaining == 0 &&
            !result.ContactUnwalkableSupport && !result.ContactEnteredSwimming && MovementBody.IsFinite(AbsoluteFeet(result, tuning)) &&
            float.IsFinite(state.VerticalVelocity) && float.IsFinite(state.HorizontalVelocity.X) && float.IsFinite(state.HorizontalVelocity.Y);
    }

    internal static bool Supported(in MovementStepResult result)
        => result.State.State.Grounded && result.ContactWalkableSupport && result.State.Selection?.Support is not null;

    internal static RangeMoveStatus Status(in MovementStepResult result, RangeMoveStatus known)
        => result.Outcome == MovementStepOutcome.PrecisionRefused ? RangeMoveStatus.Blocked :
            result.Outcome is MovementStepOutcome.EnvironmentInvalid or MovementStepOutcome.EnvironmentUnresolved or MovementStepOutcome.FrameMismatch
                ? RangeMoveStatus.Suspended : known;

    static RangeSteering Hold(RangeMoveStatus status) => new(Vector2.Zero, status);
}
