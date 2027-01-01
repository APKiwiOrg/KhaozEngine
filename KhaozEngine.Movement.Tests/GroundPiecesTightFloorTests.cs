using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;
using KhaozEngine.Tests.Movement.Fixtures;
using Xunit;

namespace KhaozEngine.Tests.Movement;

/// <summary>Walks on a floor with other captured ground so near to it that no body fits between, around the end of a
/// wall. The feet lie a little off the baked height, as those of a real body do.</summary>
public sealed class GroundPiecesTightFloorTests
{
    private const float Cell = 0.25f, Dt = 0.05f;
    private const int Side = 80, MostTicks = 390;

    private static readonly Vector2 Start = new(4.125f, 4.125f), End = new(14.125f, 5.125f);

    // From here a pursuit at 7 m/s steps over the middle of a column, where alone it hears its level, again and again.
    private static readonly Vector2 StartOfAPursuit = new(4.209f, 4.125f);

    /// <summary>Under a deck the level stays in doubt beside the middle of a column. Over ground it never does.</summary>
    private sealed record TightFloor(float Floor, float Other, MoveTuning Tuning, float FeetAbove)
    {
        internal static TightFloor Of(bool underDeck) => underDeck
            ? new(0f, 0.42f, MoveTuning.Default with { CapsuleRadius = 0.15f, CapsuleHalfHeight = 0.2f }, 0.05f)
            : new(0.65f, 0f, MoveTuning.Default with { CapsuleRadius = 0.4f, CapsuleHalfHeight = 0.5f }, 0.001f);

        internal GroundNavigation Bake()
        {
            const int Count = Side * Side;
            var options = new PhysicsNavBakeOptions(0, 0, Side * Cell, Side * Cell, Cell, 8, 9, 0.8f, 2 * Count, 2 * Count);
            var starts = new int[Count + 1];
            var surfaces = new PhysicsNavSurface[2 * Count];
            (float low, float high) = Floor < Other ? (Floor, Other) : (Other, Floor);
            for (int i = 0; i < Count; i++)
            {
                starts[i] = 2 * i;
                surfaces[2 * i] = new(low, high - low, 0u);
                surfaces[2 * i + 1] = new(high, float.PositiveInfinity, 0u);
            }
            starts[Count] = 2 * Count;
            var columns = PhysicsNavColumns.Own(options, Side, Side, starts, surfaces, []);
            return SegmentAdmissionFixture.BuildLayers(new NavAreaFootprint(columns, options, Tuning, default), Tuning, [Floor],
                allowsEdge: (x, z, nx, nz) => x < 40 == nx < 40 || (z >= 40 && nz >= 40));
        }

        internal GroundMoveContext Ground() => new((_, _) => Floor + FeetAbove);

        internal MoveState At(Vector2 place) => new()
        {
            Position = new(place.X, Floor + FeetAbove + Tuning.CapsuleHalfHeight, place.Y),
            Grounded = true,
            SpeedScale = 1f,
        };

        internal ReachTarget Target => ReachTarget.Point(At(End).Position);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AMoverThatCarriesThroughArrives(bool underDeck)
    {
        var tight = TightFloor.Of(underDeck);
        GroundNavigation whole = tight.Bake();
        using var pieces = new PathWorldLoader(whole, PathWorldPlace.AtTheOrigin(whole.Footprint.Columns.Options)).LoadAll();

        int onTheWholeMap = Walk(whole);
        int overPieces = Walk(pieces.Navigation);

        Assert.True(onTheWholeMap < MostTicks && overPieces < MostTicks, $"{onTheWholeMap} and {overPieces} ticks");
        if (!underDeck) Assert.Equal(onTheWholeMap, overPieces);

        int Walk(GroundNavigation map)
        {
            using GroundMoveContext context = tight.Ground();
            var mover = new MoveToRange(map, null, new RouteApproachOptions { CarryThroughStraightRuns = true });
            MoveState body = tight.At(Start);
            int tick = 0;
            for (; tick < MostTicks; tick++)
            {
                RangeSteering steering = mover.Tick(body, tight.Tuning, tight.Target, 0.5f, false, Dt, context);
                if (steering.Status == RangeMoveStatus.InRange) break;
                body = context.Step(body, steering.WorldDirection, false, Dt, tight.Tuning);
            }
            mover.Reset();
            return tick;
        }
    }

    [Theory]
    [InlineData(false, 4f)]
    [InlineData(false, 8f)]
    [InlineData(true, 4f)]
    [InlineData(true, 7f)]
    public void APursuitArrives(bool underDeck, float speed)
    {
        var tight = TightFloor.Of(underDeck);
        GroundNavigation whole = tight.Bake();
        using var pieces = new PathWorldLoader(whole, PathWorldPlace.AtTheOrigin(whole.Footprint.Columns.Options)).LoadAll();

        int onTheWholeMap = Chase(whole);
        int overPieces = Chase(pieces.Navigation);

        Assert.True(onTheWholeMap < MostTicks && overPieces < MostTicks, $"{onTheWholeMap} and {overPieces} ticks");
        if (!underDeck) Assert.Equal(onTheWholeMap, overPieces);

        int Chase(GroundNavigation map)
        {
            using GroundMoveContext context = tight.Ground();
            var pursuit = new GroundPursuit(map);
            MoveState body = tight.At(StartOfAPursuit);
            GroundPursuitResult found = pursuit.Admit(body, tight.Tuning, tight.Target, new(100f, 200f, 0.5f), context);
            Assert.Equal(GroundPursuitStatus.Ready, found.Status);
            body.Commitment = MovementCommitment.ForGroundTravel(1, found.Direction, speed, found.RemainingPathLength,
                timeoutSeconds: 20);
            int tick = 0;
            for (; tick < MostTicks; tick++)
            {
                found = pursuit.Tick(body, tight.Tuning, tight.Target, Dt, context);
                if (found.Status == GroundPursuitStatus.Arrived) break;
                Assert.Equal(GroundPursuitStatus.Travelling, found.Status);
                body.Commitment = GroundTravelCommitment.Steer(body.Commitment, 1, found.Direction, found.RemainingPathLength);
                body = context.Step(body, Vector2.Zero, false, Dt, tight.Tuning);
            }
            pursuit.Reset();
            return tick;
        }
    }

    [Fact]
    public void AMoverHeldWhereNothingTellsItsLevelStallsAsOnTheWholeMap()
    {
        var tight = TightFloor.Of(underDeck: true);
        GroundNavigation whole = tight.Bake();
        using var pieces = new PathWorldLoader(whole, PathWorldPlace.AtTheOrigin(whole.Footprint.Columns.Options)).LoadAll();

        int expected = TicksUntilBlocked(whole);

        Assert.True(expected < MostTicks);
        Assert.Equal(expected, TicksUntilBlocked(pieces.Navigation));

        int TicksUntilBlocked(GroundNavigation map)
        {
            using GroundMoveContext context = tight.Ground();
            var mover = new MoveToRange(map, null,
                new RouteApproachOptions { CarryThroughStraightRuns = true, Stall = new(2, 0.02f) });
            mover.Tick(tight.At(Start), tight.Tuning, tight.Target, 0.5f, false, Dt, context);
            MoveState held = tight.At(Start + new Vector2(Cell + 0.12f));
            int ticks = 0;
            while (ticks < MostTicks &&
                mover.Tick(held, tight.Tuning, tight.Target, 0.5f, false, Dt, context).Status != RangeMoveStatus.Blocked) ticks++;
            mover.Reset();
            return ticks;
        }
    }
}
