using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Movement;
using KhaozEngine.Native.Interop;
using KhaozEngine.Navigation;
using KhaozEngine.Tests.Movement.Fixtures;
using Xunit;
using static KhaozEngine.Tests.Movement.SegmentAdmissionFixture;

namespace KhaozEngine.Tests.Movement;

/// <summary>The searches of a server's movers, which take turns in one pool.</summary>
public sealed class GroundTurnWorkspacesTests
{
    private const int Slice = 7;
    private static readonly Vector3 East = new(75.5f, 0f, 50.5f), FarEast = new(100.5f, 0f, 50.5f);
    private static readonly Vector3 LongStart = new(20.5f, 0f, 20.5f), LongGoal = new(140.5f, 0f, 20.5f);

    // Three blocks in a row. The middle one is there.
    private static PathWorldLoader Row(int width = 192)
    {
        var pieces = new PathWorldLoader(Flat(width, 64, PiecesField.Tuning.CapsuleRadius), PiecesField.InOneSquare);
        pieces.Load(new NavBlockPlace(1, 0));
        return pieces;
    }

    // A wall without a gap between the two places, so the search goes on to the first block, which is not there.
    private static PathWorldLoader Walled(ulong oldBlockBytes = KhaozNative.KHAOZ_NAV_DEFAULT_OLD_BLOCK_BYTES)
    {
        var pieces = new PathWorldLoader(Flat(192, 64, PiecesField.Tuning.CapsuleRadius, allowsEdge: (x, _, nx, _) => x < 90 == nx < 90),
            PiecesField.InOneSquare, oldBlockBytes);
        pieces.Load(new NavBlockPlace(1, 0));
        return pieces;
    }

    private static List<TurnMover> Add(TurnHost host, GroundNavigation map, int count, Vector3 goal, int limit = int.MaxValue)
        => [.. Enumerable.Range(0, count).Select(_ => host.Add(map, East, goal, limit))];

    private static void SameRoute(PathPlanRequest expected, PathPlanRequest actual)
    {
        Assert.Equal((expected.Result!.Status, expected.WorkSpent), (actual.Result!.Status, actual.WorkSpent));
        Assert.Equal(expected.Result.Waypoints, actual.Result.Waypoints);
        expected.Result.LetGo();
    }

    [Fact]
    public void MoversOfEveryProfileShareTheStartsAndGetTheRoutesOfTheirOwn()
    {
        // The second profile goes round an area in the way, and the third lies in another world. The fourth has a wall with a
        // gap so far off that the default limit of cells ends the search before it, over several ticks.
        using var marked = new PathWorldLoader(Flat(128, 64, PiecesField.Tuning.CapsuleRadius,
            (x, z) => x == 88 && z < 60 ? 1u : 0u), PiecesField.InOneSquare).LoadAll();
        using PathWorldLoader other = Row();
        using var walled = new PathWorldLoader(Flat(128, 128, PiecesField.Tuning.CapsuleRadius,
            allowsEdge: (x, z, nx, nz) => x < 90 == nx < 90 || (z > 125 && nz > 125)), PiecesField.InOneSquare).LoadAll();
        GroundNavigation[] maps = [marked.Navigation, marked.Navigation.ExcludingAreas(1), other.Navigation, walled.Navigation];
        using var host = new TurnHost();
        TurnMover[] movers = [.. Enumerable.Range(0, 24).Select(i => host.Add(maps[i % 4], East, FarEast - new Vector3(0f, 0f, i),
            i % 4 == 3 ? 20_000 : int.MaxValue))];

        Assert.Equal(16, host.Tick().Starts);
        Assert.False(movers[3].IsDone);
        Assert.Equal(8, host.Tick().Starts);
        for (int tick = 0; tick < 20 && !Array.TrueForAll(movers, mover => mover.IsDone); tick++) host.Tick();
        for (int i = 0; i < 24; i++)
            SameRoute(TurnHost.Alone(maps[i % 4], East, FarEast - new Vector3(0f, 0f, i)), movers[i].Request);
        Assert.NotEqual(movers[0].Request.Result!.Waypoints, movers[1].Request.Result!.Waypoints);
        Assert.Equal(NavPathStatus.Partial, movers[3].Request.Result!.Status);
        Assert.Equal(8, host.Pool.Waits);
    }

    // Most ways take less than the work of a tick, and then the route is there in the tick in which the mover asks.
    [Theory]
    [InlineData(120, 1)]
    [InlineData(350, 2)]
    public void AMoverAlonePlansInAsManyTicksAsInAPoolOfItsOwn(int metres, int ticks)
    {
        using PathWorldLoader pieces = new PathWorldLoader(Flat(384, 16, PiecesField.Tuning.CapsuleRadius)).LoadAll();
        Vector3 start = new(5.5f, 0f, 8.5f), goal = start + new Vector3(metres, 0f, 0f);
        using var host = new TurnHost();
        TurnMover mover = host.Add(pieces.Navigation, start, goal);
        using PathPlanWorkspaces own = pieces.Navigation.CreatePlanningWorkspaces(1);
        using PathPlanRequest today = ((IIncrementalRegionPathPlanner)TurnHost.PlannerOf(pieces.Navigation)).BeginPath(start,
            Goal(goal), pieces.Navigation.AgentRadius, PathQueryBudget.Default, own);

        for (int tick = 1; tick <= ticks; tick++)
        {
            host.Tick();
            today.Advance(new(PlanningTurns.WorkOfATick));
            Assert.Equal((tick == ticks, tick == ticks), (mover.IsDone, today.State == PathPlanState.Ready));
        }
        SameRoute(today, mover.Request);
        // A pool without turns does as much in one call as its quota says.
        SameRoute(TurnHost.Alone(pieces.Navigation, start, goal), mover.Request);
    }

    [Fact]
    public void TwoHundredMoversBesideAnEditStartSixteenInATickAndShareItsWork()
    {
        using PathWorldLoader pieces = Row();
        pieces.Load(new(0, 0), new(2, 0));
        using var host = new TurnHost();
        TurnMover[] movers = [.. Enumerable.Range(0, 200).Select(i =>
            host.Add(pieces.Navigation, LongStart + new Vector3(0f, 0f, i % 20), LongGoal + new Vector3(0f, 0f, i % 20)))];

        var ticks = new List<(int Starts, long Work)>();
        while (ticks.Count < 200 && !Array.TrueForAll(movers, mover => mover.IsDone))
        {
            if (ticks.Count == 2) Assert.Equal(0u, pieces.Edit(new(1, 0)).reason);
            ticks.Add(host.Tick());
        }

        Assert.All(movers, mover => Assert.Equal(NavPathStatus.Complete, mover.Request.Result?.Status));
        Assert.All(ticks, tick => Assert.InRange(tick.Starts, 0, PlanningTurns.Places));
        Assert.All(ticks, tick => Assert.InRange(tick.Work, 0, PlanningTurns.WorkOfATick));
        Assert.True(ticks.Sum(tick => tick.Starts) > 200);
        Assert.Equal(0, host.Pool.Turns.AskedAgain);
    }

    [Fact]
    public void ASearchWhoseMapChangedLetsItGoAndStartsAgainBeforeThoseWhoAskedLater()
    {
        using PathWorldLoader pieces = Row();
        using var host = new TurnHost();
        TurnMover broken = host.Add(pieces.Navigation, East, FarEast, Slice);
        host.Tick();
        List<TurnMover> later = Add(host, pieces.Navigation, 16, FarEast);

        pieces.Show(Flat(192, 64, PiecesField.Tuning.CapsuleRadius, allowsEdge: (x, z, nx, nz) => x < 90 == nx < 90 || (z > 60 && nz > 60)));
        host.Tick();
        Assert.Equal((PlanningWait.Turn, 0ul), (broken.Turn.Waits, pieces.OldBlocks.searches));

        broken.Limit = int.MaxValue;
        host.Tick();
        Assert.Equal((2L, 2L, null), (broken.Started, later[14].Started, later[15].Started));
        for (int tick = 0; tick < 20 && !broken.IsDone; tick++) host.Tick();
        PathPlanRequest fresh = TurnHost.Alone(pieces.Navigation, East, FarEast);
        Assert.Equal(fresh.Result!.Waypoints, broken.Request.Result!.Waypoints);
        Assert.Contains(fresh.Result.Waypoints, step => step.Position.Y > 60f);
        fresh.Result.LetGo();
    }

    [Fact]
    public void AMoverThatLacksABlockLeavesItsPlaceAndStartsAgainOnlyWhenThatIsThere()
    {
        // The map ends before the middle of the block that they lack.
        using PathWorldLoader pieces = Row(width: 150);
        using var host = new TurnHost();
        var beyond = new Vector3(140.5f, 0f, 50.5f);
        List<TurnMover> lacking = Add(host, pieces.Navigation, 16, beyond);
        TurnMover near = host.Add(pieces.Navigation, East, FarEast);

        // Their tries take all starts of the tick, and none of its places.
        host.Tick();
        Assert.All(lacking, mover => Assert.Equal(PlanningWait.Block, mover.Turn.Waits));
        Assert.Equal(PlanningWait.Turn, near.Turn.Waits);
        pieces.Load(new NavBlockPlace(0, 0));
        host.Tick();
        Assert.True(near.IsDone);
        Assert.All(lacking, mover => Assert.Equal(PlanningWait.Block, mover.Turn.Waits));
        var wanted = new List<NavBlockPlace>();
        pieces.World.TakeWanted(wanted);
        host.Tick();
        pieces.World.TakeWanted(wanted);
        Assert.Equal([new(2, 0), new(2, 0)], wanted);

        pieces.Load(new NavBlockPlace(2, 0));
        host.Tick();
        host.Tick();
        PathPlanRequest alone = TurnHost.Alone(pieces.Navigation, East, beyond);
        Assert.All(lacking, mover => Assert.Equal(alone.Result!.Waypoints, mover.Request.Result?.Waypoints));
        alone.Result!.LetGo();
    }

    // The route of an idle mover can hold the old block. Without room for that the edit has to end the route first.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnEditWakesAMoverThatLacksABlockAndItTakesTheWayThatOpened(bool anIdleRouteIsInTheWay)
    {
        using PathWorldLoader pieces = anIdleRouteIsInTheWay ? Walled(oldBlockBytes: 0) : Walled();
        PathPlanRequest? idle = anIdleRouteIsInTheWay ? TurnHost.Alone(pieces.Navigation, East, East - new Vector3(5f, 0f, 0f)) : null;
        using var host = new TurnHost();
        TurnMover lacking = host.Add(pieces.Navigation, East, FarEast);
        Assert.Equal(1, host.Tick().Starts);

        // The first edit opens nothing, and wakes it once.
        Assert.Equal(0u, pieces.Edit(new(1, 0)).reason);
        Assert.Equal([1, 0], new[] { host.Tick().Starts, host.Tick().Starts });
        Assert.Equal(PlanningWait.Block, lacking.Turn.Waits);

        pieces.Show(Flat(192, 64, PiecesField.Tuning.CapsuleRadius));
        host.Tick();
        PathPlanRequest alone = TurnHost.Alone(pieces.Navigation, East, FarEast);
        Assert.Equal(NavPathStatus.Complete, lacking.Request.Result?.Status);
        Assert.Equal(alone.Result!.Waypoints, lacking.Request.Result!.Waypoints);
        alone.Result.LetGo();
        idle?.Result!.LetGo();
    }

    [Theory]
    [InlineData("another block comes")]
    [InlineData("a block goes")]
    [InlineData("an edit is refused")]
    public void AChangeThatOpensNoWayDoesNotWakeAMoverThatLacksABlock(string change)
    {
        using PathWorldLoader pieces = Walled();
        if (change == "a block goes") pieces.Load(new NavBlockPlace(2, 0));
        using var host = new TurnHost();
        TurnMover lacking = host.Add(pieces.Navigation, East, FarEast);
        // It tries once by itself and once after an edit, which it then knows.
        Assert.Equal(1, host.Tick().Starts);
        Assert.Equal(0u, pieces.Edit(new(1, 0)).reason);
        Assert.Equal(1, host.Tick().Starts);

        if (change == "another block comes") pieces.Load(new NavBlockPlace(2, 0));
        else if (change == "a block goes") pieces.Unload(new NavBlockPlace(2, 0));
        // A block that is not there cannot be taken away.
        else Assert.NotEqual(0u, pieces.Change([new(1, 0)], [new(2, 0)]).present);

        Assert.Equal(0, host.Tick().Starts);
        Assert.Equal(PlanningWait.Block, lacking.Turn.Waits);
    }

    [Fact]
    public void AMoverThatIsThrownAwayHoldsNeitherAPlaceNorOldBlocks()
    {
        using PathWorldLoader pieces = Row();
        using var host = new TurnHost();
        List<TurnMover> gone = Add(host, pieces.Navigation, 17, FarEast, Slice);
        host.Tick();
        Assert.Equal(0u, pieces.Edit(new(1, 0)).reason);
        Assert.Equal(16ul, pieces.OldBlocks.searches);

        foreach (TurnMover mover in gone) mover.Asks = false;
        // So few that most of the searches are not used again.
        List<TurnMover> next = Add(host, pieces.Navigation, 3, FarEast);
        host.Tick();
        host.Tick();

        Assert.Equal(0ul, pieces.OldBlocks.searches);
        Assert.All(next, mover => Assert.Equal(2L, mover.Started));

        // One that only slept begins again, and not in the search that it had.
        (gone[3].Asks, gone[3].Limit) = (true, int.MaxValue);
        for (int tick = 0; tick < 3; tick++) host.Tick();
        PathPlanRequest alone = TurnHost.Alone(pieces.Navigation, East, FarEast);
        Assert.Equal(alone.Result!.Waypoints, gone[3].Request.Result?.Waypoints);
        alone.Result.LetGo();
    }

    [Fact]
    public void ACancelledRequestLeavesItsPlaceOrTheRowAtOnce()
    {
        using PathWorldLoader pieces = Row();
        using var host = new TurnHost();
        List<TurnMover> searching = Add(host, pieces.Navigation, 16, FarEast, Slice);
        List<TurnMover> waiting = Add(host, pieces.Navigation, 2, FarEast);
        host.Tick();

        searching[5].Request.Cancel();
        waiting[0].Request.Cancel();
        host.Tick();

        Assert.Equal((null, 1L), (waiting[0].Started, waiting[1].Started));
        Assert.Equal(0u, pieces.Edit(new(1, 0)).reason);
        Assert.Equal(15ul, pieces.OldBlocks.searches);
    }

    [Fact]
    public void ADisposedPoolEndsItsSearchesAndRefusesThoseThatWait()
    {
        using PathWorldLoader pieces = Row();
        using var host = new TurnHost();
        List<TurnMover> movers = Add(host, pieces.Navigation, 17, FarEast, Slice);
        host.Tick();

        host.Pool.Dispose();

        Assert.All(movers.Take(16), mover => Assert.Equal(PathPlanState.Cancelled, mover.Request.State));
        Assert.Throws<ObjectDisposedException>(() => movers[16].Request.Advance(new(Slice)));
        Assert.Equal(PathPlanState.Cancelled, movers[16].Request.State);
        Assert.Throws<ObjectDisposedException>(() => host.Pool.BeginTick(1));
    }

    [Fact]
    public void AMoverBringsItsTurnWhereMoversTakeTurnsAndOnlyThere()
    {
        using PathWorldLoader pieces = Row();
        using var turns = new GroundTurnWorkspaces(PathQueryBudget.Default);
        using var own = (GroundPlanningWorkspaces)pieces.Navigation.CreatePlanningWorkspaces(1);

        Assert.Throws<ArgumentException>("turn", () => Begin(turns, null));
        Assert.Throws<ArgumentException>("turn", () => Begin(own, new()));

        PathPlanRequest Begin(GroundPlanningWorkspaces pool, PlanningTurn? turn) => pool.Begin(
            TurnHost.PlannerOf(pieces.Navigation), East, Goal(FarEast), PathQueryBudget.Default, () => { }, turn);
    }

    [Trait(WholeMapOnly.Reason, WholeMapOnly.Refused)]
    [Fact]
    public void AWholeMapIsRefused()
    {
        using var turns = new GroundTurnWorkspaces(PathQueryBudget.Default);

        Assert.Throws<ArgumentException>("workspaces", () => turns.Validate(PiecesField.Whole, PathQueryBudget.Default));
    }
}
