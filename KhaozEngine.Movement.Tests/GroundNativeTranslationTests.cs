using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;
using KhaozEngine.Tests.Movement.GroundCorpus;
using Xunit;
using static KhaozEngine.Tests.Movement.SegmentAdmissionFixture;

namespace KhaozEngine.Tests.Movement;

public sealed class GroundNativeTranslationTests
{
    // The cell at x 1.5 is exactly body radius plus range from the target, so one float less would pass it by.
    [Fact]
    public void AReachGoalKeepsTheExactRange()
    {
        GroundNavigation navigation = Flat(8, 1, 0.25f);
        var target = ReachTarget.Point(new Vector3(3.5f, 0.75f, 0.5f));
        var reach = new ReachGoalSnapshot(target, 1.75f, 0.25f, 0.75f);

        NavPath path = navigation.Planner.FindPath(new Vector3(0.5f, 0f, 0.5f),
            reach.CreateRegion(ReachGoalSnapshot.AnchorFor(target)), 0.25f, PathQueryBudget.Default);

        Assert.Equal(NavPathStatus.Complete, path.Status);
        Assert.Equal(new Vector2(1.5f, 0.5f), path.Waypoints[^1].Position);
    }

    // The exclusion rule finds a terrain drop by its cells, so a link of another kind between them carries it too.
    [Fact]
    public void ALinkBetweenATerrainDropsCellsCarriesItsShellAreas()
    {
        CorpusFixture terrain = CorpusFixtures.Create("terrain-descent");
        GroundNavigation baked = terrain.Map;
        NavLink drop = baked.Graph.Links.First(link => baked.Terrain!.Route(link) == ContactDropRoute.Terrain);
        NavLink[] links = [drop, drop with { Kind = NavLinkKind.Hop }];
        var graph = new NavTraversalGraph(new NavSpace(baked.Graph.Space.Layers, links), baked.Graph.AgentRadius,
            baked.Graph.AgentHeight, baked.Graph.Layers, links);
        var navigation = new GroundNavigation(graph, terrain.Tuning, baked.Footprint, false, 6, true);
        navigation.AttachTerrain(baked.Terrain!.Evidence, [drop], baked.Terrain.SlopeCos);

        khaoz_nav_link[] native = GroundNativeMapBuilder.Links(navigation);

        Assert.Equal(2, native.Length);
        Assert.All(native, link => Assert.Equal((byte)1, link.terrain));
        Assert.NotEqual(0u, native[0].areas);
        Assert.Equal(native[0].areas, native[1].areas);
    }
}
