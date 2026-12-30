using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;
using KhaozEngine.Tests.Movement.GroundCorpus;
using KhaozEngine.Tests.Navigation;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Movement;

/// <summary>The managed search and the native one on seeded random questions, in one go and in slices.</summary>
public sealed class GroundRandomComparisonTests(ITestOutputHelper output)
{
    private const int Questions = 200;

    public static IEnumerable<object[]> Sets => CorpusFixtures.Names.Select((name, index) => new object[] { name, index });

    [Theory]
    [MemberData(nameof(Sets))]
    public void TheNativeSearchAnswersLikeTheManagedOne(string name, int seed)
        => Compare(CorpusFixtures.Create(name).Map, 4177 + seed, straightens: name is not ("directed" or "terrain-descent"));

    // The recorded sets hold no rotated layer.
    [Fact]
    public void TheNativeSearchAnswersLikeTheManagedOneOnARotatedLayer() => Compare(Rotated(), 977, straightens: true);

    private static GroundNavigation Rotated()
    {
        const int side = 12, cover = 32;
        var options = new PhysicsNavBakeOptions(0, 0, cover, cover, 1, 8, 9, 0.8f, cover * cover, cover * cover);
        var starts = new int[cover * cover + 1];
        var surfaces = new PhysicsNavSurface[cover * cover];
        for (int i = 0; i < surfaces.Length; i++)
        {
            starts[i] = i;
            surfaces[i] = new(0, float.PositiveInfinity, i % 11 == 3 ? 1u : 0u);
        }
        starts[^1] = surfaces.Length;
        var columns = PhysicsNavColumns.Own(options, cover, cover, starts, surfaces, []);
        var tuning = MoveTuning.Default with { CapsuleRadius = 0.25f };
        var grid = NavGrid.FromSurfaces(side, side, 1f, 12f, 6f,
            (x, z) => new NavSurfaceSample((x, z) is not (5, >= 2 and <= 9), 0f, float.PositiveInfinity),
            stepHeight: 0.4f, agentHeight: 1.5f, yawRadians: 0.6f);
        var accepted = new bool[side * side];
        var exits = new byte[side * side];
        (int X, int Z)[] offsets = [(1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (1, -1), (-1, 1), (-1, -1)];
        for (int z = 0; z < side; z++)
            for (int x = 0; x < side; x++)
                accepted[z * side + x] = grid.ClearanceAt(x, z) != 0;
        for (int z = 0; z < side; z++)
            for (int x = 0; x < side; x++)
                for (int i = 0; i < offsets.Length; i++)
                {
                    int nx = x + offsets[i].X, nz = z + offsets[i].Z;
                    if (accepted[z * side + x] && (uint)nx < side && (uint)nz < side && accepted[nz * side + nx] &&
                        accepted[z * side + nx] && accepted[nz * side + x])
                        exits[z * side + x] |= (byte)(1 << i);
                }
        var space = new NavSpace([grid]);
        var graph = new NavTraversalGraph(space, tuning.CapsuleRadius, 2f * tuning.CapsuleHalfHeight,
            [new NavTraversalLayer(side, side, accepted, exits)], []);
        return new GroundNavigation(graph, tuning, new NavAreaFootprint(columns, options, tuning, default));
    }

    // On two of the maps every waypoint is needed, so no route there can be shortened.
    private void Compare(GroundNavigation map, int seed, bool straightens)
    {
        var random = new Random(seed);
        uint present = 0;
        foreach (PhysicsNavSurface surface in map.Footprint.Columns.Surfaces) present |= surface.Areas;
        uint area = present == 0 ? CorpusFixtures.Area : present & (~present + 1);
        var sides = new Dictionary<uint, Side> { [0] = new(map) };
        sides[area] = new(map.ExcludingAreas(area));
        var reached = new Reached(straightens);
        // Rare kinds of answers get more questions until each has been compared.
        int index = 0;
        for (; index < Questions || (!reached.Everything && index < 10 * Questions); index++)
        {
            Side side = sides[random.Next(3) == 0 ? area : 0];
            side.Ask(random, $"seed {seed}, question {index}", reached);
        }
        foreach (Side side in sides.Values) side.Dispose();
        output.WriteLine($"{index} questions, {reached}");
        // A generator that only ever misses the map would compare nothing.
        Assert.True(reached.Everything, reached.ToString());
    }

    private sealed class Reached(bool straightens)
    {
        private readonly int[] _complete = new int[5];
        private int _unreachable, _shortened;

        internal bool Everything => _complete.All(count => count > 0) && _unreachable > 0 &&
            _shortened > 0 == straightens;

        internal void Add(int kind, NavPath raw, NavPath final)
        {
            if (raw.Status == NavPathStatus.Complete) _complete[kind]++;
            if (raw.Status == NavPathStatus.Unreachable) _unreachable++;
            if (final.Waypoints.Count < raw.Waypoints.Count) _shortened++;
        }

        public override string ToString()
            => $"complete by kind {string.Join(' ', _complete)}, unreachable {_unreachable}, shortened {_shortened}";
    }

    private sealed class Side(GroundNavigation view) : IDisposable
    {
        private readonly ManagedGround _managed = new(view);
        private readonly CorpusRoutePrice _prices = new(view);
        private PathPlanWorkspaces? _pool;

        internal void Ask(Random random, string label, Reached reached)
        {
            Vector3 start = Feet(random);
            int kind = random.Next(5);
            bool straighten = random.Next(2) == 0;
            var budget = new PathQueryBudget
            {
                MaxExpandedNodes = random.Next(4) == 0 ? random.Next(1, 24) : PathQueryBudget.Default.MaxExpandedNodes,
                SnapRadius = PathQueryBudget.Default.SnapRadius,
                WalkOnly = random.Next(4) == 0,
            };
            label += $", kind {kind}, straighten {straighten}, start {start}";

            if (kind == 0)
            {
                Vector3 to = Feet(random);
                NavPath raw = _managed.FindPath(start, to, view.AgentRadius, budget);
                Judge(_managed.Ask(start, to, budget), view.Ask(view.ToPoint(start, to, budget, false)));
                reached.Add(kind, raw, Check(raw, view.Ask(view.ToPoint(start, to, budget, false)),
                    view.Ask(view.ToPoint(start, to, budget, straighten))));
                return;
            }

            NavGoalRegion goal = Goal(random, kind);
            var question = CorpusQuestion.Path(start, new(GoalKind.Point, goal.Anchor));
            long expanded = _managed.Grid.SynchronousWorkForTests.Expanded;
            int certificates = _managed.Grid.SynchronousWorkForTests.Certificates;
            NavPath managed = _managed.FindPath(start, goal, view.AgentRadius, budget);
            NavNativeRoute native = view.Ask(view.ToRegion(start, goal, budget, false));
            Judge(_managed.Ask(start, goal, budget), native);
            Assert.True(_managed.Grid.SynchronousWorkForTests.Expanded - expanded == native.Expanded, $"{label}. Expanded.");
            Assert.True(_managed.Grid.SynchronousWorkForTests.Certificates - certificates == (native.Certified ? 1 : 0),
                $"{label}. Certificate.");
            double price = _prices.Sum(view, question, managed);
            Assert.True(BitConverter.DoubleToInt64Bits(price) == BitConverter.DoubleToInt64Bits(native.Price),
                $"{label}. Price {price} against {native.Price}.");
            NavPath expected = Check(managed, native,
                view.Ask(view.ToRegion(start, goal, budget, straighten)));

            reached.Add(kind, managed, expected);
            foreach (int quota in new[] { 1, 64 }) Sliced(random, start, goal, budget, straighten, quota, expected, label);

            // The reference knows no refusal before a search, so it opens cells where a certified answer opens none.
            void Judge(ReferenceRoute judged, NavNativeRoute found)
            {
                Same(judged.Path, found.Path, $"{label}. Reference route.");
                Assert.True((found.Certified ? 0 : judged.Expanded) == found.Expanded,
                    $"{label}. Opened {found.Expanded} against {judged.Expanded}.");
                Assert.True(judged.Price == found.Price, $"{label}. Price {found.Price} against {judged.Price}.");
            }

            NavPath Check(NavPath raw, NavNativeRoute found, NavNativeRoute final)
            {
                Same(raw, found.Path, $"{label}. Raw route.");
                NavPath wanted = straighten
                    ? new ManagedRouteStraightener(new Fixed(raw), view.Space,
                            (from, to) => ManagedGround.AllowsSegment(view, from, to))
                        .FindPath(start, default(Vector3), view.AgentRadius, budget)
                    : raw;
                Same(wanted, final.Path, $"{label}. Final route.");
                return wanted;
            }
        }

        private void Sliced(Random random, Vector3 start, NavGoalRegion goal, PathQueryBudget budget, bool straighten,
            int quota, NavPath expected, string label)
        {
            IIncrementalRegionPathPlanner planner = new GroundPlanner(view, straighten);
            _pool ??= view.CreatePlanningWorkspaces(1);
            using PathPlanRequest request = planner.BeginPath(start, goal, view.AgentRadius, budget, _pool);
            for (int call = 0; request.State == PathPlanState.Pending; call++)
            {
                Assert.True(call < 2_000_000, $"{label}. The sliced request does not end.");
                request.Advance(new(quota));
            }
            Same(expected, request.Result!, $"{label}. Sliced at quota {quota}.");

            float reach = random.Next(3) == 0 ? 4f : 0.6f;
            Vector3 feet = random.Next(8) == 0 ? start : start + new Vector3(
                reach * ((float)random.NextDouble() - 0.5f), 0.2f * ((float)random.NextDouble() - 0.5f),
                reach * ((float)random.NextDouble() - 0.5f));
            bool same = BitConverter.SingleToInt32Bits(feet.X) == BitConverter.SingleToInt32Bits(start.X) &&
                feet.Y == start.Y && feet.Z == start.Z;
            Assert.True(request.StartsFrom(feet) == (same || _managed.SharesStart(start, feet)),
                $"{label}. StartsFrom {feet}.");
        }

        // Feet near a cell of some layer, sometimes between cells, above the floor or outside the map.
        private Vector3 Feet(Random random)
        {
            NavGrid grid = view.Space.Layers[random.Next(view.Space.Layers.Count)];
            int x = random.Next(-1, grid.Width + 1), z = random.Next(-1, grid.Height + 1);
            // Sparse maps need most points on a cell with a floor, or nearly every question misses.
            for (int draw = 0; draw < 40 && random.Next(5) != 0 && grid.RestingHeightAt(x, z) is null; draw++)
                (x, z) = (random.Next(grid.Width), random.Next(grid.Height));
            Vector2 centre = grid.CellCenter(x, z);
            float height = grid.RestingHeightAt(x, z) ?? grid.RestingHeightAt(
                Math.Clamp(x, 0, grid.Width - 1), Math.Clamp(z, 0, grid.Height - 1)) ?? 0f;
            float Spread() => random.Next(2) == 0 ? 0f : grid.CellSize * ((float)random.NextDouble() - 0.5f);
            float lift = random.Next(6) == 0 ? (float)random.NextDouble() * 2f - 1f : 0f;
            return new(centre.X + Spread(), height + lift, centre.Y + Spread());
        }

        private NavGoalRegion Goal(Random random, int kind)
        {
            Vector3 target = Feet(random);
            float radius = view.AgentRadius, half = view.AgentHeight * 0.5f;
            float range = (float)random.NextDouble() * 2f;
            if (kind == 4)
            {
                float extent = view.Space.Layers[0].CellSize + range;
                int strip = random.Next(2);
                return new NavGoalRegion(target, extent, feet => ((int)MathF.Floor(feet.X) & 1) == strip &&
                    Vector3.Distance(feet, target) <= extent);
            }

            ReachTarget reach = kind switch
            {
                1 => ReachTarget.Capsule(new MovementBody(target + new Vector3(0f, 0.7f, 0f), 0.3f, 0.7f)),
                2 => ReachTarget.Box(target, new(0.2f + range * 0.2f, 0.4f, 0.3f), (float)random.NextDouble() * 6f - 3f),
                _ => ReachTarget.Point(target + new Vector3(0f, half, 0f)),
            };
            return new ReachGoalSnapshot(reach, range, radius, half).CreateRegion(ReachGoalSnapshot.AnchorFor(reach));
        }

        private static void Same(NavPath expected, NavPath actual, string label)
        {
            Assert.True(expected.Status == actual.Status, $"{label} Status {expected.Status} against {actual.Status}.");
            Assert.True(WaypointBits.Copy(expected).SequenceEqual(WaypointBits.Copy(actual)),
                $"{label} {string.Join(' ', expected.Waypoints)} against {string.Join(' ', actual.Waypoints)}.");
        }

        public void Dispose() => _pool?.Dispose();

        private sealed class Fixed(NavPath path) : IRegionPathPlanner
        {
            public NavPath FindPath(Vector3 start, Vector3 goal, float agentRadius, PathQueryBudget budget) => path;

            public NavPath FindPath(Vector3 start, NavGoalRegion goal, float agentRadius, PathQueryBudget budget) => path;
        }
    }
}
