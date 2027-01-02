using System;
using System.Numerics;
using KhaozEngine.Locomotion;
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADropInTheLiveGroundEndsTheWalkAlsoWhileTheMapChanges(bool changes)
    {
        using var pieces = new PathWorldLoader(Whole, InOneSquare).LoadAll();
        using GroundMoveContext context = ChangingGround(changes ? pieces : null, 5.6f, -2f);
        MoveToRange mover = Mover(pieces, limited: false);

        int ticks = 1;
        while (ticks < TenSeconds && Tick(mover, new(5.5f, 5.5f), context).Status != RangeMoveStatus.Blocked) ticks++;
        mover.Reset();

        // Twice three seconds after the first tick.
        Assert.Equal(121, ticks);
    }

    [Fact]
    public void ARefusalByAMapThatChangesCostsNoTime()
    {
        using var pieces = new PathWorldLoader(Whole, InOneSquare).LoadAll();
        using GroundMoveContext flat = Ground(), raised = ChangingGround(pieces, 0f, 1f);
        MoveToRange mover = Mover(pieces, limited: false);
        Tick(mover, new(5.5f, 5.5f), flat);
        NavPath route = Assert.IsType<NavPath>(mover.ActivePathForTests);
        MoveState above = At(5.5f, 5.5f);
        above.Position += Vector3.UnitY;
        Assert.False(pieces.Navigation.AllowsSegment(Vector3.UnitY + new Vector3(5.5f, 0f, 5.5f), new(5.8f, 1f, 5.5f)));

        for (int tick = 0; tick < TenSeconds; tick++)
            Assert.Equal(new(Vector2.Zero, RangeMoveStatus.Following),
                mover.Tick(above, Tuning, Target(90.5f, 5.5f), 0.5f, true, Dt, raised));

        Assert.Same(route, mover.ActivePathForTests);
        mover.Reset();
    }

    // Ground that lies elsewhere from a place on. The map changes whenever somebody asks for it.
    private static GroundMoveContext ChangingGround(PathWorldLoader? pieces, float from, float height) => new((x, _) =>
    {
        if (x < from) return 0f;
        if (pieces is not null)
            using (pieces.World.Revision.BeginChange())
                return height;
        return height;
    });

    // Without a limit of its own a mover over pieces still gives up where it gets no nearer.
    private static MoveToRange Mover(PathWorldLoader pieces, bool limited)
        => limited ? new(pieces.Navigation, null, Limited) : new(pieces.Navigation);

    private static RangeSteering Tick(MoveToRange mover, Vector2 at, GroundMoveContext context)
        => mover.Tick(At(at.X, at.Y), Tuning, Target(90.5f, 5.5f), 0.5f, true, Dt, context);
}
