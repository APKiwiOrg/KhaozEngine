using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Navigation;
using Xunit;
using static KhaozEngine.Navigation.PlanningRank;
using static KhaozEngine.Tests.Navigation.PlanningCrowd;

namespace KhaozEngine.Tests.Navigation;

/// <summary>Who starts a search in which tick, without a map and without a search.</summary>
public sealed class PlanningTurnsTests
{
    // The busy movers plan again and again, so their row never gets empty. They ask first and have all of the first tick.
    [Theory]
    [InlineData(200, 0, FiveMetres, 0, 0, 12, 0)]
    [InlineData(0, 200, FiveMetres, 0, 0, 0, 12)]
    [InlineData(200, 0, FiveMetres, 0, 40, 17, 0)]
    [InlineData(0, 200, FiveMetres, 40, 0, 0, 50)]
    [InlineData(200, 0, FiveMetres, 40, 0, 14, 0)]
    [InlineData(5000, 0, FiveMetres, 0, 0, 312, 0)]
    [InlineData(5000, 0, FiveMetres, 0, 40, 417, 0)]
    [InlineData(0, 5000, FiveMetres, 40, 0, 0, 1250)]
    [InlineData(5000, 1, FiveMetres, 0, 0, 312, 1)]
    [InlineData(200, 0, ThirtyMetres, 0, 0, 61, 0)]
    public void NobodyWaitsLongerThanTheRowsSay(int near, int far, int work, int busyNear, int busyFar,
        int longestNear, int longestFar)
    {
        var crowd = new PlanningCrowd();
        crowd.Add(busyNear, Near, work, wantsMore: true);
        crowd.Add(busyFar, Far, work, wantsMore: true);
        List<Planner> nearOnes = crowd.Add(near, Near, work), farOnes = crowd.Add(far, Far, work);

        Assert.Equal((longestNear, longestFar), (crowd.LongestWait(nearOnes), crowd.LongestWait(farOnes)));
        Assert.All(crowd.Ticks, tick => Assert.InRange(tick.Starts, 0, 16));
        Assert.All(crowd.Ticks, tick => Assert.InRange(tick.Work, 0, 2_400_000));
    }

    [Fact]
    public void AnotherOrderOfTheCallsOnlyChangesWhoGoesFirst()
    {
        PlanningCrowd one = Ask(reversed: false), other = Ask(reversed: true);

        Assert.Equal(one.Ticks, other.Ticks);
        Assert.Equal(one.Movers.Select(mover => mover.FirstStart), other.Movers.Select(mover => mover.FirstStart));
        Assert.Equal(one.Movers.Select(mover => mover.FirstStart).Order(), one.Movers.Select(mover => mover.FirstStart));

        static PlanningCrowd Ask(bool reversed)
        {
            var crowd = new PlanningCrowd();
            List<Planner> movers = crowd.Add(200, Near);
            if (reversed) crowd.Movers.Reverse();
            crowd.LongestWait(movers);
            return crowd;
        }
    }

    [Fact]
    public void AMoverThatComesNearGoesBeforeTheNearOnesThatAskedAfterIt()
    {
        var crowd = new PlanningCrowd();
        crowd.Add(100, Far);
        List<Planner> comes = crowd.Add(1, Far);
        crowd.Add(100, Near);
        crowd.Tick();

        comes[0].Turn.Rank = Near;

        // It says so in tick 1, after the turns of that tick were given.
        Assert.Equal(2, crowd.LongestWait(comes));
    }

    [Theory]
    [InlineData(1, 2_400_000)]
    [InlineData(7, 342_857)]
    [InlineData(16, 150_000)]
    public void TheSearchesOfATickShareItsWorkEvenly(int searches, int share)
    {
        var turns = new PlanningTurns();
        List<PlanningTurn> movers = Searching(turns, searches);

        turns.BeginTick(2);

        foreach (PlanningTurn mover in movers)
        {
            Assert.Equal(share, turns.Ask(mover));
            // What one leaves is no gain for the next, or the order of the calls would count.
            turns.Spend(mover, 1);
            Assert.Equal(share - 1, turns.Ask(mover));
        }
        Assert.Equal(0, turns.Ask(new PlanningTurn()));
    }

    [Fact]
    public void WhoBeginsDuringATickGetsWhatIsLeftOfIt()
    {
        var turns = new PlanningTurns();
        turns.BeginTick(1);
        PlanningTurn first = new(), second = new(), third = new();

        int alone = turns.Ask(first);
        turns.Spend(first, 1_500_000);
        int next = turns.Ask(second);
        turns.Spend(second, 750_001);
        int last = turns.Ask(third);

        Assert.Equal((2_400_000, 900_000, 0), (alone, next, last));
        Assert.Equal(PlanningWait.Turn, third.Waits);
    }

    [Fact]
    public void WhoDoesNotAskForATickIsOut()
    {
        var turns = new PlanningTurns();
        List<PlanningTurn> gone = Searching(turns, 16);
        PlanningTurn asleep = new(), awake = new();
        turns.BeginTick(2);
        foreach (PlanningTurn mover in gone) turns.Ask(mover);
        turns.Ask(asleep);
        turns.Ask(awake);

        turns.BeginTick(3);
        bool early = turns.Ask(awake) > 0;
        turns.BeginTick(4);
        int found = turns.Ask(awake);
        turns.Ask(asleep);

        Assert.False(early);
        Assert.Equal(2_400_000, found);
        Assert.All(gone, mover => Assert.False(mover.Searches));
        Assert.Equal(PlanningWait.Turn, asleep.Waits);
    }

    [Fact]
    public void WhoSleptWhileEveryPlaceWasTakenComesBackBehindTheOthers()
    {
        var turns = new PlanningTurns();
        List<PlanningTurn> searching = Searching(turns, 16);
        List<PlanningTurn> others = [.. Enumerable.Range(0, 16).Select(_ => new PlanningTurn())];
        var sleeper = new PlanningTurn();
        turns.Ask(sleeper);
        for (int tick = 2; tick < 5; tick++)
        {
            turns.BeginTick(tick);
            foreach (PlanningTurn mover in searching.Concat(others)) turns.Ask(mover);
        }

        turns.Ask(sleeper);
        foreach (PlanningTurn mover in searching) turns.Leave(mover);
        turns.BeginTick(5);

        Assert.All(others, mover => Assert.True(turns.Ask(mover) > 0));
        Assert.Equal(0, turns.Ask(sleeper));
    }

    [Fact]
    public void ATickThatBeginsTwiceStartsNothingMore()
    {
        var turns = new PlanningTurns();
        List<PlanningTurn> movers = [.. Enumerable.Range(0, 40).Select(_ => new PlanningTurn())];
        turns.BeginTick(1);
        Assert.Equal(16, Starts());
        turns.BeginTick(2);
        Assert.Equal(16, Starts());

        turns.BeginTick(2);

        Assert.Equal(0, Starts());
        Assert.Equal(1, turns.TicksBegunAgain);

        int Starts()
        {
            int starts = 0;
            foreach (PlanningTurn mover in movers.ToArray())
            {
                if (turns.Ask(mover) == 0) continue;
                turns.Leave(mover);
                movers.Remove(mover);
                starts++;
            }
            return starts;
        }
    }

    [Fact]
    public void WithoutATickNobodyStartsAndTheCountShowsIt()
    {
        var turns = new PlanningTurns();
        PlanningTurn first = new(), second = new();

        for (int asked = 0; asked < 10; asked++) Assert.Equal((0, 0), (turns.Ask(first), turns.Ask(second)));

        Assert.Equal(18, turns.AskedAgain);
        turns.BeginTick(1);
        Assert.True(turns.Ask(first) > 0 && turns.Ask(second) > 0);
        Assert.Equal(18, turns.AskedAgain);
    }

    [Fact]
    public void AMoverThatLacksABlockGivesItsPlaceBackAndSaysWhy()
    {
        var turns = new PlanningTurns();
        PlanningTurn lacking = Searching(turns, 16)[0], waiting = new();
        Assert.Equal(PlanningWait.None, lacking.Waits);

        turns.LackBlock(lacking);
        turns.Ask(waiting);

        Assert.Equal((PlanningWait.Block, PlanningWait.Turn), (lacking.Waits, waiting.Waits));
        turns.BeginTick(2);
        Assert.True(turns.Ask(waiting) > 0);
        Assert.Equal(0, turns.Ask(lacking));
        Assert.Equal(PlanningWait.Turn, lacking.Waits);
    }

    [Fact]
    public void AMoverBesideSomebodyWhoEditsNowAndThenGetsItsRouteBeforeTheOthers()
    {
        var crowd = new PlanningCrowd();
        crowd.Add(16, Near, ThirtyMetres);
        Planner beside = crowd.Add(1, Near, ThirtyMetres, breaks: 2)[0];
        List<Planner> others = crowd.Add(200, Near, ThirtyMetres);

        while (beside.Done is null) crowd.Tick();

        Assert.Equal(3, beside.Starts);
        Assert.Contains(others, other => other.FirstStart is null);
    }

    // Alone the others wait 12 and 312 ticks. A broken try keeps its place for two ticks, so three tries of sixteen take
    // six, and one more because the first mover begins before the rest.
    [Theory]
    [InlineData(200, 19)]
    [InlineData(5000, 319)]
    public void MoversBesideABlockThatIsAlwaysEditedHoldTheOthersUpForThreeTries(int count, int longest)
    {
        var crowd = new PlanningCrowd();
        List<Planner> beside = crowd.Add(16, Near, int.MaxValue, breaks: int.MaxValue), others = crowd.Add(count, Near);

        Assert.Equal(longest, crowd.LongestWait(others));
        // Then it is their turn again.
        for (int tick = 0; tick < 3; tick++) crowd.Tick();
        Assert.All(beside, mover => Assert.True(mover.Starts > 3));
    }

    // In the other row they weigh like movers that plan again and again, and in the same row like 200 more that asked before.
    [Theory]
    [InlineData(200, 0, 0, 200, 17)]
    [InlineData(5000, 0, 0, 200, 417)]
    [InlineData(0, 5000, 200, 0, 1250)]
    [InlineData(200, 0, 200, 0, 24)]
    [InlineData(5000, 0, 200, 0, 324)]
    public void MoversThatEveryEditWakesForNothingHoldNobodyUpForLongerThanOthersWould(int near, int far,
        int lackingNear, int lackingFar, int longest)
    {
        var crowd = new PlanningCrowd();
        crowd.Add(lackingNear, Near, lacksBlock: true);
        crowd.Add(lackingFar, Far, lacksBlock: true);
        List<Planner> waiting = [.. crowd.Add(near, Near), .. crowd.Add(far, Far)];

        Assert.Equal(longest, crowd.LongestWait(waiting));
        Assert.All(crowd.Ticks, tick => Assert.InRange(tick.Starts, 0, 16));
    }

    [Fact]
    public void CallsThatOverlapAreRefused()
    {
        var turns = new PlanningTurns();
        turns.BeginTick(1);
        var mover = new PlanningTurn();
        using (turns.Enter()) Assert.Throws<InvalidOperationException>(() => turns.Ask(mover));

        Assert.True(turns.Ask(mover) > 0);
    }

    // Movers whose searches all began in tick 1.
    private static List<PlanningTurn> Searching(PlanningTurns turns, int count)
    {
        turns.BeginTick(1);
        List<PlanningTurn> movers = [.. Enumerable.Range(0, count).Select(_ => new PlanningTurn())];
        foreach (PlanningTurn mover in movers) Assert.True(turns.Ask(mover) > 0);
        return movers;
    }
}
