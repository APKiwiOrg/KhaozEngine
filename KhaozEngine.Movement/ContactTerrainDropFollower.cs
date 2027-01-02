using System;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Navigation;
using static KhaozEngine.Movement.ContactDropFollower;
using static KhaozEngine.Movement.RangeApproachCore;

namespace KhaozEngine.Movement;

/// <summary>Executes only the stored terrain policy. Predicted state must be witnessed by the next supplied body.</summary>
internal sealed class ContactTerrainDropFollower(GroundNavigation navigation, NavDropTraversal traversal, NavWorldDrop? pieces = null)
{
    ContactTerrainDropCertificate? _recorded;
    ContactTerrainDropAttempt? _attempt;
    ContactDropExecutionBasis? _execution;
    bool _interrupted;
    internal ContactDropRuntimeRefusal Refusal { get; private set; }
    /// <summary>Whether the body runs as its preview did.</summary>
    internal bool IsProved => _execution is not null;
    internal bool Preparing => Refusal == ContactDropRuntimeRefusal.None &&
        (_attempt is null || _attempt.Policy.Phase == ContactTerrainDropPhase.LaunchPrefix);

    /// <inheritdoc cref="ContactDropFollower.LeadsToGoal"/>
    internal Func<bool>? LeadsToGoal { get; set; }

    /// <inheritdoc cref="ContactDropFollower.MustAsk"/>
    internal bool MustAsk { get; private set; }

    internal RangeSteering Tick(in MoveState body, in MoveTuning tuning, bool run, float dt,
        GroundMoveContext context, PlayerPathInput? input, out bool complete, out bool replan)
    {
        complete = replan = MustAsk = false;
        if (Refusal != ContactDropRuntimeRefusal.None) return Blocked();
        try { return TickCore(body, tuning, run, dt, context, input, out complete, out replan); }
        catch (PhysicsNavDescentEvidenceException failure) when (failure.Reason == PhysicsNavDescentEvidenceReason.DependencyMissing)
        {
            _attempt = null;
            _execution = null;
            Refusal = ContactDropRuntimeRefusal.DependencyMissing;
            return Blocked();
        }
    }

    RangeSteering TickCore(in MoveState body, in MoveTuning tuning, bool run, float dt,
        GroundMoveContext context, PlayerPathInput? input, out bool complete, out bool replan)
    {
        complete = replan = false;
        if (_execution is not null &&
            (!_execution.Matches(body, run, dt, context.NavigationFrame) || !KeepsItsHold(pieces, body))) _interrupted = true;
        if (_interrupted)
        {
            replan = body.Grounded && !body.Swimming;
            return Hold(replan ? RangeMoveStatus.Following : RangeMoveStatus.Suspended);
        }
        Vector3 feet = Feet(body, tuning);
        if (_attempt is null)
        {
            if (!body.Grounded || body.Swimming) return Hold(RangeMoveStatus.Suspended);
            if (!GroundTraversalProbe.Near(feet, traversal.StartFeet))
            {
                float bound = TravelBound(body, tuning, run, dt, context);
                if (bound == 0) return Hold(RangeMoveStatus.Following);
                Vector2 direction = BoundedDirection(new(traversal.StartFeet.X - feet.X, traversal.StartFeet.Z - feet.Z), bound);
                var aligned = Predict(body, direction, run, dt, tuning, context, playerInput: input);
                bool steps = Accepted(aligned, tuning, context) && Supported(aligned);
                if (steps && navigation.AllowsSegment(feet, AbsoluteFeet(aligned, tuning)))
                    return new(direction, RangeMoveStatus.Following);
                // As over an edge, the refusal can be the answer of another map.
                return Hold(steps && pieces is { IsOnTheSameMap: false }
                    ? RangeMoveStatus.WaitingForPath : Status(aligned, RangeMoveStatus.Following));
            }
            if (body.SpeedScale == 0 || (run ? tuning.RunSpeed : tuning.WalkSpeed) == 0) return Hold(RangeMoveStatus.Following);
            if (pieces is not null && !pieces.TakeHold()) return Hold(RangeMoveStatus.WaitingForPath);
            var basis = new ContactDropPredictionBasis();
            var preview = pieces is null
                ? ContactTerrainDropPreview.Prove(navigation, traversal, body, tuning, run, dt, context, basis, input, out var refusal)
                : ContactTerrainDropPreview.Prove(Recorded(pieces, tuning),
                    ContactDropControl.PreviewSteps(pieces.Slices.Seconds, pieces.Slices.Count, dt), navigation, traversal,
                    body, tuning, run, dt, context, basis, input, out refusal);
            if (preview != RangeMoveStatus.Dropping) return Refused(preview, refusal);
            ContactTerrainDropCertificate? certificate = _recorded;
            if (pieces is null && !navigation.Terrain!.TryGet(traversal.Link, out certificate)) return Hold(RangeMoveStatus.Blocked);
            var attempt = new ContactTerrainDropAttempt(certificate!, context.NavigationFrame, tuning, navigation.MaxDropMetres);
            if (!attempt.Predict(body, Vector2.Zero, run, dt, tuning, context, basis, input,
                    initial: true, hold: true, out var held)) return Refused(Status(held, RangeMoveStatus.Blocked), attempt.Policy.Refusal);
            (_attempt, _execution) = (attempt, new(basis, run, dt, context.NavigationFrame));
        }
        if (body.Swimming) return Hold(RangeMoveStatus.Suspended);
        var water = context.SampleWaterForPacing(body, tuning, out float scale);
        if (water.Swimming) return Hold(RangeMoveStatus.Suspended);
        bool hold = _attempt.Policy.Phase == ContactTerrainDropPhase.TerminalHold;
        bool witnessedHold = _attempt.Policy.Complete;
        Vector2 command = hold ? Vector2.Zero : ContactDropControl.Input(body, traversal.LandingFeet, tuning, run, scale, dt);
        var stepBasis = new ContactDropPredictionBasis();
        bool prepares = Preparing;
        if (!_attempt.Predict(body, command, run, dt, tuning, context, stepBasis, input,
                initial: false, hold, out var next))
        {
            replan = _attempt.Policy.Refusal == ContactTerrainDropRefusal.UnexpectedSupport && body.Grounded && !body.Swimming;
            return replan ? Hold(RangeMoveStatus.Following)
                : Refused(Status(next, RangeMoveStatus.Blocked), _attempt.Policy.Refusal);
        }
        if (!_execution!.SameEnvironment(stepBasis))
        {
            _interrupted = true;
            replan = body.Grounded && !body.Swimming;
            return Hold(replan ? RangeMoveStatus.Following : RangeMoveStatus.Suspended);
        }
        if (_attempt.Policy.Complete && witnessedHold)
        {
            // The supplied body now authenticates the previously issued terminal Hold, not just its prediction.
            complete = body.Grounded && GroundTraversalProbe.Near(feet, traversal.LandingFeet);
            return Hold(complete ? RangeMoveStatus.Following : RangeMoveStatus.Blocked);
        }
        if (prepares && !Preparing && LeadsToGoal?.Invoke() == false)
        {
            // The policy has taken the step already, so the next try begins at the start of the drop.
            _attempt = null;
            _execution = null;
            MustAsk = true;
            return Hold(RangeMoveStatus.WaitingForPath);
        }
        _execution.Expect(next);
        _attempt.Policy.ReadyToHold(AbsoluteFeet(next, tuning));
        return new(command, RangeMoveStatus.Dropping);
    }

    ContactTerrainDropCertificate Recorded(NavWorldDrop drop, in MoveTuning tuning) =>
        _recorded ??= new(new(drop.Descent!, traversal, tuning, navigation.Areas), tuning, navigation.MaxDropMetres);

    RangeSteering Refused(RangeMoveStatus status, ContactTerrainDropRefusal refusal)
    {
        if (status == RangeMoveStatus.Blocked && refusal == ContactTerrainDropRefusal.Representation)
            Refusal = ContactDropRuntimeRefusal.ShapesChanged;
        return Hold(status) with { DropRefusal = Refusal };
    }

    RangeSteering Blocked() => new(Vector2.Zero, RangeMoveStatus.Blocked) { DropRefusal = Refusal };
    static RangeSteering Hold(RangeMoveStatus status) => new(Vector2.Zero, status);
}
