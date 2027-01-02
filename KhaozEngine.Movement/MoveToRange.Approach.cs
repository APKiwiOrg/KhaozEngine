using System.Numerics;
using KhaozEngine.Locomotion;
using static KhaozEngine.Movement.RangeApproachCore;

namespace KhaozEngine.Movement;

public sealed partial class MoveToRange
{
    private bool TryApproach(in MoveState body, in MoveTuning tuning, in ReachTarget target, float range,
        bool run, float dt, GroundMoveContext context, float bound, out Vector2 command)
    {
        Vector2 closest = ClosestHorizontal(body.Position, target);
        command = BoundedDirection(closest - new Vector2(body.Position.X, body.Position.Z), bound);
        if (command == Vector2.Zero) return false;
        MoveState predicted = context.Step(body, command, run, dt, tuning);
        // The actual shape at the core's predicted support height must intersect this tick's segment.
        if (!MovementBody.IsFinite(predicted.Position) || !ReachGeometry.Within(Body(predicted, tuning), target, range) ||
            !AllowsStep(body, predicted, tuning, context))
            return false;
        command = StopAtRange(body, tuning, target, range, run, dt, context, command, predicted, _admits);
        MoveState accepted = context.Step(body, command, run, dt, tuning);
        return AllowsStep(body, accepted, tuning, context);
    }

    // A body that was pushed off its route can stand beside a block that the route never needed.
    private bool WaitsForGround(in MoveState body, in MoveState predicted, in MoveTuning tuning)
        => _navigation is { Map.CanWait: true } && !_options.GoesWithoutMissingBlocks &&
            _navigation.Map.WaitsFor(Feet(body, tuning), Feet(predicted, tuning));

    // A body that something pushed to an edge goes back by a route of its own, which begins at the stand that it goes to.
    private bool NeedsWayBack(Vector3 feet, Vector2 activeWaypoint)
        => _navigation?.Map.WayBack(feet) is { } stand && new Vector2(stand.X, stand.Z) != activeWaypoint;

    private bool AllowsStep(in MoveState body, in MoveState predicted, in MoveTuning tuning, GroundMoveContext context)
    {
        if (!CanStand(predicted)) return false;
        Vector3 from = Feet(body, tuning), to = Feet(predicted, tuning);
        if (!_allowsSegment(from, to) && _navigation?.Map.AllowsStepBack(from, to) != true) return false;
        return CanLand(predicted, tuning, context);
    }

    private bool CanStand(in MoveState predicted)
        => (predicted.Swimming ? _options.SteerWhileSwimming : predicted.Grounded) && MovementBody.IsFinite(predicted.Position);

    private bool CanLand(in MoveState predicted, in MoveTuning tuning, GroundMoveContext context)
        => _options.SteerWhileSwimming || context.Medium is null || context.CanLandWithoutSwimming(predicted, tuning);
}
