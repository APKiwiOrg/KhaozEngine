using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;

namespace KhaozEngine.Tests.Navigation.NativeJudge;

/// <summary>One question to both searches. A goal without a region is a point.</summary>
internal readonly record struct JudgeQuestion(Vector3 Start, Vector3 Goal, NavGoalRegion? Region, string Shape, float Radius,
    PathQueryBudget Budget);

/// <summary>Draws questions from a fixed seed: ends in the open, on walls, on borders, on corners and outside.</summary>
internal sealed class JudgeQuestions(JudgeMap map, int seed)
{
    /// <summary>The kinds of region goals. The last one is a function that only C# can judge.</summary>
    internal static readonly string[] Shapes = ["capsule", "box", "reach", "function"];

    static readonly float[] Radii = [0f, 0f, 0.3f, 0.9f, 1.6f];
    static readonly float[] Snaps = [0f, 1f, 1.7f, 2.5f, 4f];
    static readonly int[] Limits = [0, 4, 30, 200, 100_000, 100_000, 100_000];

    readonly Random _random = new(seed);
    readonly Random _drops = new(seed + 1);
    readonly NavLink[] _landings = (map.Graph?.Links ?? map.Space.Links).Where(link => link.Kind == NavLinkKind.Drop).ToArray();

    internal JudgeQuestion Next(bool region)
    {
        float cell = map.Space.Layers[0].CellSize;
        Vector3 goal = Point(), start = Point();
        if (_landings.Length > 0 && _drops.Next(6) == 0) (start, goal) = AcrossADrop();
        (NavGoalRegion? target, string shape) = region ? Region(goal, cell) : (null, "point");
        return new(start, goal, target, shape, map.Graph?.AgentRadius ?? Pick(Radii) * cell, new PathQueryBudget
        {
            MaxExpandedNodes = Pick(Limits),
            SnapRadius = Pick(Snaps) * cell,
            WalkOnly = _random.Next(4) == 0,
        });
    }

    internal Vector3 Point()
    {
        int layer = _random.Next(map.Space.Layers.Count);
        NavGrid grid = map.Space.Layers[layer];
        float x = _random.Next(grid.Width), z = _random.Next(grid.Height);
        switch (_random.Next(8))
        {
            case 0:
                break; // A corner of four cells.
            case 1:
                (x, z) = (_random.Next(2) * grid.Width, z + 0.5f);
                break;
            case 2:
                (x, z) = (x + 0.5f, _random.Next(2) == 0 ? -Near(3f) : grid.Height + Near(3f));
                break;
            case 3:
                Seek(open: false);
                (x, z) = (x + Near(1f), z + Near(1f));
                break;
            case 4:
                (x, z) = (x + Near(1f), z + Near(1f));
                break;
            default:
                Seek(open: true);
                (x, z) = (x + Near(1f), z + Near(1f));
                break;
        }
        // The place in the plane, turned and moved as the grid places its own cells.
        Vector2 zero = grid.CellCenter(0, 0), along = grid.CellCenter(1, 0) - zero, across = grid.CellCenter(0, 1) - zero;
        Vector2 at = grid.YawRadians == 0f
            ? new Vector2(grid.OriginX + x * grid.CellSize, grid.OriginZ + z * grid.CellSize)
            : zero + (x - 0.5f) * along + (z - 0.5f) * across;
        float floor = float.IsFinite(grid.YMin) ? grid.YMin + 0.5f : 0f;
        float height = _random.Next(6) switch { 0 => floor + 1.5f, 1 => floor - 1.2f, 2 => 40f, _ => floor + 0.1f };
        return new(at.X, height, at.Y);

        void Seek(bool open)
        {
            for (int tries = 0; tries < 60 && grid.IsPassable((int)x, (int)z, 0f) != open; tries++)
                (x, z) = (_random.Next(grid.Width), _random.Next(grid.Height));
        }
    }

    // From the cell above a drop to a place in the cell below it, where a route has to land first and then walk.
    (Vector3 Start, Vector3 Goal) AcrossADrop()
    {
        NavLink drop = _landings[_drops.Next(_landings.Length)];
        return (In(drop.FromLayer, drop.FromX, drop.FromZ), In(drop.ToLayer, drop.ToX, drop.ToZ));

        Vector3 In(int layer, int x, int z)
        {
            NavGrid grid = map.Space.Layers[layer];
            Vector2 centre = grid.CellCenter(x, z);
            return new(centre.X + Off(grid), grid.RestingHeightAt(x, z) ?? 0f, centre.Y + Off(grid));
        }

        float Off(NavGrid grid) => ((float)_drops.NextDouble() - 0.5f) * 0.6f * grid.CellSize;
    }

    (NavGoalRegion, string) Region(Vector3 goal, float cell)
    {
        const float halfHeight = 0.9f;
        float radius = MathF.Min(0.4f * cell, 0.2f);
        float range = Pick([0f, 1f, 2.5f, 5f]) * cell;
        var centre = goal + new Vector3(0f, halfHeight, 0f);
        ReachTarget target;
        string shape;
        switch (_random.Next(5))
        {
            case 0:
                target = ReachTarget.Capsule(new MovementBody(centre, MathF.Min(0.6f * cell, 0.3f), halfHeight));
                shape = "capsule";
                break;
            case 1:
                target = ReachTarget.Box(centre, new Vector3(1.5f, 0.5f, 0.4f) * cell, (float)_random.NextDouble() * 3f);
                shape = "box";
                break;
            case 2:
                target = ReachTarget.Point(centre);
                shape = "reach";
                break;
            default:
                float extent = range + cell;
                bool ring = _random.Next(2) == 0;
                return (new NavGoalRegion(goal, extent, feet =>
                {
                    float distance = Vector2.Distance(new(feet.X, feet.Z), new(goal.X, goal.Z));
                    return MathF.Abs(feet.Y - goal.Y) < 2f && distance <= extent && (!ring || distance >= extent * 0.5f);
                }), "function");
        }
        var reach = new ReachGoalSnapshot(target, range, radius, halfHeight);
        return (reach.CreateRegion(ReachGoalSnapshot.AnchorFor(target)), shape);
    }

    float Near(float most) => (float)_random.NextDouble() * most;

    T Pick<T>(T[] values) => values[_random.Next(values.Length)];
}
