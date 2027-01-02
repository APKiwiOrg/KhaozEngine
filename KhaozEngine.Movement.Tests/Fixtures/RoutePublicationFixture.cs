using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;
using static KhaozEngine.Tests.Movement.SegmentAdmissionFixture;

namespace KhaozEngine.Tests.Movement;

/// <summary>A frozen query of the publication tests.</summary>
internal sealed record RoutePublicationFixture(string Name, IIncrementalRegionPathPlanner Planner,
    Vector3 Start, NavGoalRegion Destination, PathQueryBudget Budget, float Radius = 0f)
{
    internal PathPlanRequest Begin(PathPlanWorkspaces pool)
        => Planner.BeginPath(Start, Destination, Radius, Budget, pool);

    internal PathPlanWorkspaces CreatePool() => Planner.CreateWorkspaces(1, Budget);

    internal static IEnumerable<RoutePublicationFixture> StraighteningRows()
    {
        yield return Straightened("columns", Flat(64, 40, 10f), Feet(16, 20), Feet(34, 20));

        // Narrow vertical and horizontal routes exercise row projection and graph crossing respectively.
        yield return Straightened("rows-mixed", Flat(3, 64, 0f), Feet(1, 2), Feet(1, 60));
        yield return Straightened("crossings-mixed", Flat(64, 3, 0f), Feet(2, 1), Feet(60, 1));

        // Every endpoint visits the entire layer list. Only the base layer has a member at the goal height.
        const int layers = 256;
        var flat = Flat(24, 3, 0f);
        NavGrid upper = NavGrid.FromSurfaces(24, 3, 1f, 0f, 0f,
            static (_, _) => new NavSurfaceSample(true, 4f, float.PositiveInfinity), 0.5f, 1f);
        var multiple = new NavSpace([flat.Graph.Space.Layers[0], .. Enumerable.Repeat(upper, layers - 1)]);
        var graph = new NavTraversalGraph(multiple, flat.Graph.AgentRadius, flat.Graph.AgentHeight,
            Enumerable.Repeat(flat.Graph.Layers[0], layers).ToArray(), []);
        var layered = new GroundNavigation(graph, MoveTuning.Default with { CapsuleRadius = 0f }, flat.Footprint);
        yield return Straightened("endpoint-layers", layered, Feet(1, 1), Feet(21, 1));
    }

    internal static IEnumerable<RoutePublicationFixture> WholeRoutes()
    {
        yield return Walk("small", 12);
        yield return Walk("median", 82);
        yield return Walk("maximum", 153);

        // This radius keeps the centre line on one row while the two side guards each span two.
        static RoutePublicationFixture Walk(string name, int distance)
            => Straightened(name, Flat(distance + 4, 3, 0.01f), Feet(1, 1), Feet(distance + 1, 1));
    }

    static RoutePublicationFixture Straightened(string name, GroundNavigation navigation, Vector3 start, Vector3 goal)
        => new(name, new GroundPlanner(navigation, straighten: true), start, Goal(goal), PathQueryBudget.Default, navigation.AgentRadius);

    static Vector3 Feet(int x, int z) => new(x + 0.5f, 0f, z + 0.5f);
}
