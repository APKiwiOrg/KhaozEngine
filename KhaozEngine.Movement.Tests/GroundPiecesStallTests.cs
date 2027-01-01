using System;
using System.Numerics;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;
using KhaozEngine.Tests.Movement.Fixtures;
using Xunit;
using static KhaozEngine.Tests.Movement.Fixtures.PiecesField;

namespace KhaozEngine.Tests.Movement;

/// <summary>What counts for the stall limit of a mover while the loader works on its path world.</summary>
public sealed class GroundPiecesStallTests
{
    private const float Dt = 0.05f;
    private const int MoreTicksThanTheLimit = 8, TenSeconds = 200;

    private static readonly GroundNavigation Whole = SegmentAdmissionFixture.Flat(128, 64, Tuning.CapsuleRadius);
    private static readonly RouteApproachOptions Limited = new() { Stall = new(2, 0.02f) };

    [Theory]
    [InlineData(0f, true)]
    [InlineData(0.000005f, true)]
    [InlineData(0f, false)]
    public void AMoverOnAWaypointOnlyStallsOnceALongChangeIsOver(float besideIt, bool limited)
    {
        using var pieces = new PathWorldLoader(Whole, InOneSquare).LoadAll();
        using var context = Ground();
        MoveToRange mover = Mover(pieces, limited);
        int moreTicks = limited ? MoreTicksThanTheLimit : TenSeconds;
        Tick(mover, new(5.5f, 5.5f), context);
        Vector2 waypoint = Assert.IsType<NavPath>(mover.ActivePathForTests).Waypoints[mover.ActiveWaypointIndexForTests].Position;
        waypoint.X += besideIt;

        using (pieces.World.Revision.BeginChange())
            for (int tick = 0; tick < moreTicks; tick++)
                Assert.Equal(RangeMoveStatus.Following, Tick(mover, waypoint, context).Status);

        RangeSteering after = Tick(mover, waypoint, context);
        Assert.Equal(RangeMoveStatus.Following, after.Status);
        Assert.NotEqual(Vector2.Zero, after.WorldDirection);

        RangeMoveStatus held = after.Status;
        for (int tick = 0; tick < moreTicks && held != RangeMoveStatus.Blocked; tick++)
            held = Tick(mover, waypoint, context).Status;
        mover.Reset();
        Assert.Equal(RangeMoveStatus.Blocked, held);
    }

    [Fact]
    public void AMoverWhosePlansNeverMatchTheMapWaitsWithoutStalling()
    {
        using var context = Ground();
        var mover = new MoveToRange(new SegmentAdmissionFixture.FixedPath(NavPath.MapChanged), Whole.Graph.Space,
            (_, _) => true, null, Limited);

        for (int tick = 0; tick < MoreTicksThanTheLimit; tick++)
            Assert.Equal(RangeMoveStatus.WaitingForPath, Tick(mover, new(5.5f, 5.5f), context).Status);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void AMoverThatSomethingElseHoldsStallsAsOnAMapThatStays(bool changesDuringTheTick, bool limited)
    {
        using var pieces = new PathWorldLoader(Whole, InOneSquare).LoadAll();
        using var context = Ground();

        Assert.Equal(TicksUntilBlocked(_ => { }), TicksUntilBlocked(tick =>
        {
            if (changesDuringTheTick)
                using (pieces.World.Revision.BeginChange()) tick();
            else
                Assert.Equal(0u, pieces.Edit(new(1, 0)).reason);
        }));

        int TicksUntilBlocked(Action<Action> loader)
        {
            MoveToRange mover = Mover(pieces, limited);
            bool blocked = false;
            int ticks = 0;
            for (; !blocked && ticks < TenSeconds; ticks++)
            {
                bool ticked = false;
                loader(Once);
                if (!ticked) Once();

                void Once()
                {
                    ticked = true;
                    blocked = Tick(mover, new(5.5f, 5.5f), context).Status == RangeMoveStatus.Blocked;
                }
            }
            mover.Reset();
            Assert.True(blocked);
            return ticks;
        }
    }

    // Without a limit of its own a mover over pieces still gives up where it gets no nearer.
    private static MoveToRange Mover(PathWorldLoader pieces, bool limited)
        => limited ? new(pieces.Navigation, null, Limited) : new(pieces.Navigation);

    private static RangeSteering Tick(MoveToRange mover, Vector2 at, GroundMoveContext context)
        => mover.Tick(At(at.X, at.Y), Tuning, Target(90.5f, 5.5f), 0.5f, true, Dt, context);
}
