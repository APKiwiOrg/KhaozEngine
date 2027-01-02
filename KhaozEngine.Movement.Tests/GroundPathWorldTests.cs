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

    private static NavNativeQuery Straight(GroundNavigation navigation, Vector3 from, Vector3 to)
        => NavNativeQuery.ToPoint(from, to, navigation.AgentRadius, Budget, straighten: true);

    private static NavNativeRoute Whole(GroundNavigation navigation, Vector3 from, Vector3 to)
        => navigation.Map.FindPath(new(from, to, null, Budget, Straighten: true), MissingBlocks.Close);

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
                NavNativeQuery query = Straight(navigation, feet[from], feet[to]);
                NavNativeRoute expected = Whole(navigation, feet[from], feet[to]);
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
        NavNativeQuery query = Straight(navigation, feet[0], feet[^1]);
        NavPath expected = Whole(navigation, feet[0], feet[^1]).Path;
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

    [Fact]
    public void AStreamingSearchResumesAfterTheManagedLoaderPublishesItsBlock()
    {
        GroundNavigation navigation = CorpusFixtures.Create("flat").Map;
        using NavNativeHandle budget = NavNativeHandle.CreateBudget(KHAOZ_NAV_DEFAULT_OLD_BLOCK_BYTES);
        using NavNativeHandle world = PathWorldFixture.Load(navigation, budget: budget);
        using var search = new NavNativeSearch();
        Vector3[] feet = CorpusFixtures.AcceptedFeet(navigation);
        var requested = new khaoz_nav_world_question
        {
            question = Straight(navigation, feet[0], feet[^1]).Question,
            keep_route = 1,
        };
        var waypoints = new khaoz_nav_waypoint[256];
        var missing = new khaoz_nav_block_place { x = 0, z = 0 };
        Assert.Equal(0u, world.Change([], [missing]).present);
        khaoz_nav_world_answer stopped = search.AskWorld(world, requested, [], waypoints, [], out NavNativeHandle? absent);
        Assert.Null(absent);
        Assert.Equal((byte)khaoz_nav_state.KHAOZ_NAV_STATE_MISSING_BLOCK, stopped.answer.state);
        Assert.Equal((missing.x, missing.z), (stopped.missing.x, stopped.missing.z));

        var columns = navigation.Footprint.Columns;
        PathWorldPlace place = PathWorldPlace.AtTheOrigin(columns.Options);
        var body = new khaoz_nav_square_body { numbers = GroundNativeMapBuilder.Body(navigation) };
        byte[] packed = PathWorldFixture.Write(navigation, columns, body, 0, 0, place);
        ulong blocks = PathWorldFixture.Read(packed, body, 0, 0, columns.Options, place, PathWorldFixture.Rules,
            out khaoz_nav_refusal refused);
        try
        {
            Assert.Equal(0u, refused.present);
            Assert.Equal(0u, world.Change([blocks], []).present);
            requested.question.resume = 1;
            khaoz_nav_world_answer answer = search.AskWorld(world, requested, [], waypoints, [], out NavNativeHandle? kept);
            using NavNativeHandle? route = kept;
            Assert.Equal((byte)khaoz_nav_state.KHAOZ_NAV_STATE_READY, answer.answer.state);
            Assert.Equal((byte)khaoz_nav_status.KHAOZ_NAV_STATUS_COMPLETE, answer.answer.status);
            Assert.NotNull(route);
            Assert.True(route.RouteIsCurrent());
            using (NavNativeHandle? drop = route.HoldDrop([missing]))
            {
                Assert.Equal(0u, world.Change([], [missing]).present);
                Assert.False(route.RouteIsCurrent());
                Assert.Equal(1UL, budget.OldBlocks().drops);
            }
            Assert.Equal(0UL, budget.OldBlocks().bytes);
        }
        finally
        {
            Assert.Equal(0, khaoz_nav_blocks_release(blocks));
        }
    }
}
