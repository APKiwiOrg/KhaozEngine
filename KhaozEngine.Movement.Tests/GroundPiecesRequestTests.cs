using System;
using System.Numerics;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;
using KhaozEngine.Tests.Movement.Fixtures;
using Xunit;
using static KhaozEngine.Tests.Movement.Fixtures.PiecesField;

namespace KhaozEngine.Tests.Movement;

public sealed class GroundPiecesRequestTests
{
    private static readonly Vector3 Start = new(75.5f, 0, 50.5f);
    private static readonly PathWorkBudget All = new(int.MaxValue);

    [Fact]
    public void ARequestThatRejoinsKeepsItsPlaceAheadOfNewRequests()
    {
        using var pieces = Edge();
        using var pool = pieces.Navigation.CreatePlanningWorkspaces(1);
        IIncrementalRegionPathPlanner planner = new GroundPlanner(pieces.Navigation, false, MissingBlocks.Wait);

        using var returning = Ask(40.5f);
        returning.Advance(All);
        using var owner = Ask(80.5f);
        owner.Advance(new(1));
        pieces.Load(new NavBlockPlace(0, 0));
        returning.Advance(All);
        owner.Advance(All);
        using var newcomer = Ask(85.5f);
        newcomer.Advance(All);
        PathPlanState newcomerBeforeReturning = newcomer.State;
        returning.Advance(All);
        newcomer.Advance(All);

        owner.Result?.LetGo();
        returning.Result?.LetGo();
        newcomer.Result?.LetGo();
        Assert.Equal(PathPlanState.Pending, newcomerBeforeReturning);
        Assert.Equal(PathPlanState.Ready, returning.State);
        Assert.Equal(PathPlanState.Ready, newcomer.State);

        PathPlanRequest Ask(float x) => planner.BeginPath(Start, SegmentAdmissionFixture.Goal(new(x, 0, 50.5f)),
            Tuning.CapsuleRadius, PathQueryBudget.Default, pool);
    }

    private static PathWorldLoader Edge()
    {
        var pieces = new PathWorldLoader(SegmentAdmissionFixture.Flat(128, 64, Tuning.CapsuleRadius), InOneSquare);
        pieces.Load(new NavBlockPlace(1, 0));
        return pieces;
    }

    private static RangeMoveStatus Tick(MoveToRange mover, float targetX, GroundMoveContext context)
        => mover.Tick(At(75.5f, 50.5f), Tuning, Target(targetX, 50.5f), 0.5f, true, 0.6f, context).Status;
}
