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
    private const int MoreTicksThanTheLimit = 8;

    private static readonly GroundNavigation Whole = SegmentAdmissionFixture.Flat(128, 64, Tuning.CapsuleRadius);
    private static readonly RouteApproachOptions Limited = new() { Stall = new(2, 0.02f) };

    [Theory]
    [InlineData(0f)]
    [InlineData(0.000005f)]
    public void AMoverOnAWaypointOnlyStallsOnceALongChangeIsOver(float besideIt)
    {
        using var pieces = new PathWorldLoader(Whole, InOneSquare).LoadAll();
        using var context = Ground();
        var mover = new MoveToRange(pieces.Navigation, null, Limited);
        Tick(mover, new(5.5f, 5.5f), context);
        Vector2 waypoint = Assert.IsType<NavPath>(mover.ActivePathForTests).Waypoints[mover.ActiveWaypointIndexForTests].Position;
        waypoint.X += besideIt;

        using (pieces.World.Revision.BeginChange())
            for (int tick = 0; tick < MoreTicksThanTheLimit; tick++)
                Assert.Equal(RangeMoveStatus.Following, Tick(mover, waypoint, context).Status);

        RangeSteering after = Tick(mover, waypoint, context);
        Assert.Equal(RangeMoveStatus.Following, after.Status);
        Assert.NotEqual(Vector2.Zero, after.WorldDirection);

        RangeMoveStatus held = after.Status;
        for (int tick = 0; tick < MoreTicksThanTheLimit && held != RangeMoveStatus.Blocked; tick++)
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
    [InlineData(false)]
    [InlineData(true)]
    public void AMoverThatSomethingElseHoldsStallsAsOnAMapThatStays(bool changesDuringTheTick)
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
            var mover = new MoveToRange(pieces.Navigation, null, Limited);
            int ticks = 0;
            for (bool blocked = false; !blocked && ticks < 4 * MoreTicksThanTheLimit; ticks++)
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
            return ticks;
        }
    }

    private static RangeSteering Tick(MoveToRange mover, Vector2 at, GroundMoveContext context)
        => mover.Tick(At(at.X, at.Y), Tuning, Target(90.5f, 5.5f), 0.5f, true, 0.05f, context);
}
