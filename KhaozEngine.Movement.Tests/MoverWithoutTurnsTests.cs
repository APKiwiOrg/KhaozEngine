using System.Linq;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;
using KhaozEngine.Tests.Movement.Fixtures;
using KhaozEngine.Tests.Shared;
using Xunit;
using static KhaozEngine.Tests.Movement.Fixtures.PiecesField;

namespace KhaozEngine.Tests.Movement;

/// <summary>A mover that shares no pool with others never waits for a turn.</summary>
public sealed class MoverWithoutTurnsTests
{
    private const int WholeQuestion = int.MaxValue;

    // Its goal moves on its way, and over pieces its ground is edited and a block is missing for a while.
    // Expected are the routes, the ticks on which they came, the changes of the status and the tick of the arrival.
    [Theory]
    [InlineData(false, 0, "C087ABBD906CC17D/15C6F45D756BF572 2 216")]
    [InlineData(false, WholeQuestion, "C087ABBD906CC17D/15C6F45D756BF572 2 216")]
    [InlineData(false, 2_000, "BFC316E185EB9A85/9F566FE8A99A8436 9 426")]
    [InlineData(true, 0, "C1B016E616EB62D9/893F1E0824B09AB8 4 339")]
    [InlineData(true, WholeQuestion, "C1B016E616EB62D9/7A4201F5C64CD6ED 4 340")]
    [InlineData(true, 2_000, "6D5D2D9F3F19C6B7/A0DB71D2FBC63B41 17 886")]
    public void ItFindsTheSameRoutesOnTheSameTicksAsBeforeTurnsCame(bool overPieces, int quota, string expected)
    {
        using var pieces = new PathWorldLoader(Whole, InOneSquare);
        pieces.Load([.. pieces.Blocks.Where(block => block != Late)]);
        GroundNavigation map = overPieces ? pieces.Navigation : Whole;
        using GroundMoveContext context = Ground();
        using PathPlanWorkspaces? pool = quota > 0 ? map.CreatePlanningWorkspaces(1) : null;
        var walk = new PiecesWalk(new MoveToRange(map, pool is null ? null : new() { Planning = new(new(quota), pool) },
            new RouteApproachOptions { StraightenRoutes = true, CarryThroughStraightRuns = true }), At(60.5f, 20.5f), Tuning, Target(80.5f, 30.5f), 0.5f, run: true, context);
        var digest = new PathPublicationDigest();
        (RangeMoveStatus Status, int Changes, int Tick) last = default;
        NavPath? known = null;
        for (int tick = 0; tick < 3_000; tick++)
        {
            if (tick % 40 == 39) walk.Target = Target(80.5f + tick / 40 % 4, tick < 60 ? 30.5f : 70.5f);
            if (overPieces && tick is 25 or 100) Assert.Equal(0u, pieces.Edit(pieces.BlockAt(walk.Feet)).reason);
            if (overPieces && tick == 200) pieces.Load(Late);
            RangeMoveStatus status = walk.Tick().Status;
            if (walk.Mover.ActivePathForTests is { } route && !ReferenceEquals(route, known)) digest.Append(known = route, tick);
            if (tick == 0 || status != last.Status) last = (status, last.Changes + 1, tick);
            if (status == RangeMoveStatus.InRange) break;
        }
        walk.Mover.Reset();

        Assert.Equal(RangeMoveStatus.InRange, last.Status);
        // A run that cuts every map has no whole one, and its slices hold other units.
        if (overPieces || !CutGroundMap.CutsEveryMap) Assert.Equal(expected, $"{digest.Hex} {last.Changes} {last.Tick}");
    }

    private static NavBlockPlace Late => new(1, 1);
}
