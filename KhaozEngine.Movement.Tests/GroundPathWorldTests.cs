using System;
using System.Linq;
using System.Numerics;
using System.Threading;
using KhaozEngine.Movement;
using KhaozEngine.Native.Interop;
using KhaozEngine.Navigation;
using KhaozEngine.Tests.Movement.Fixtures;
using KhaozEngine.Tests.Movement.GroundCorpus;
using Xunit;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Tests.Movement;

public sealed class GroundPathWorldTests
{
    private static readonly PathQueryBudget Budget = PathQueryBudget.Default;

    [Theory]
    [InlineData("two-layers", true)]
    [InlineData("drop", false)]
    public void APathWorldGivesTheRoutesOfTheWholeProfile(string name, bool acrossSquares)
    {
        GroundNavigation navigation = CorpusFixtures.Create(name).Map;
        using NavNativeHandle world = PathWorldFixture.Load(navigation,
            acrossSquares ? PathWorldPlace.AcrossSquares(navigation.Footprint.Columns.Options) : null);
        using var search = new NavNativeSearch();
        Vector3[] feet = CorpusFixtures.AcceptedFeet(navigation);
        int complete = 0;
        for (int from = 0; from < feet.Length; from += 7)
            for (int to = from % 5; to < feet.Length; to += 11)
            {
                NavNativeQuery query = navigation.ToPoint(feet[from], feet[to], Budget, straighten: true);
                NavNativeRoute expected = navigation.Ask(query);
                khaoz_nav_answer answer = search.Start(world, query);
                NavPath route = search.Path(answer);
                Assert.Equal(expected.Path.Status, route.Status);
                Assert.Equal(expected.Price, answer.price);
                Assert.Equal(expected.Path.Waypoints.Select(step => (step.Position, step.Kind)),
                    route.Waypoints.Select(step => (step.Position, step.Kind)));
                if (route.Status == NavPathStatus.Complete) complete++;
            }
        Assert.NotEqual(0, complete);
    }

    [Fact]
    public void AClosedPathWorldIsRefusedAndClosingItAgainDoesNothing()
    {
        GroundNavigation navigation = CorpusFixtures.Create("flat").Map;
        NavNativeHandle world = PathWorldFixture.Load(navigation);
        ulong token = world.Token;
        world.Dispose();
        world.Dispose();

        Assert.Equal((int)khaoz_status_code.KHAOZ_ERROR_STALE_HANDLE, khaoz_nav_world_release(token));
        Assert.True(world.IsClosed);
    }

    [Fact]
    public void ASearchFinishesOnAPathWorldThatIsClosedMeanwhile()
    {
        GroundNavigation navigation = CorpusFixtures.Create("flat").Map;
        Vector3[] feet = CorpusFixtures.AcceptedFeet(navigation);
        NavNativeQuery query = navigation.ToPoint(feet[0], feet[^1], Budget, straighten: true);
        NavPath expected = navigation.Ask(query).Path;
        NavNativeHandle world = PathWorldFixture.Load(navigation);
        using var search = new NavNativeSearch();
        khaoz_nav_answer answer = search.Start(world, query, workLimit: 1);
        Assert.Equal((byte)khaoz_nav_state.KHAOZ_NAV_STATE_WORK_LIMIT, answer.state);
        using var searching = new ManualResetEventSlim();
        using var closed = new ManualResetEventSlim();
        var searcher = new Thread(() =>
        {
            answer = search.Resume(1);
            searching.Set();
            closed.Wait();
            while (answer.state == (byte)khaoz_nav_state.KHAOZ_NAV_STATE_WORK_LIMIT) answer = search.Resume(50);
        });

        searcher.Start();
        searching.Wait();
        byte stateWhenClosed = answer.state;
        world.Dispose();
        closed.Set();
        searcher.Join();

        Assert.Equal((byte)khaoz_nav_state.KHAOZ_NAV_STATE_WORK_LIMIT, stateWhenClosed);
        NavPath route = search.Path(answer);
        Assert.Equal(NavPathStatus.Complete, route.Status);
        Assert.Equal(expected.Waypoints.Select(step => step.Position), route.Waypoints.Select(step => step.Position));
    }
}
