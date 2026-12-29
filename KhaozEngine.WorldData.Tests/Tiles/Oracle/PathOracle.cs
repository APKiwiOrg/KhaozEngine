using System;
using System.Collections.Generic;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

/// <summary>Frozen TilePathfinder searches over a payload of queries and ordered map patches.</summary>
internal static partial class PathOracle
{
    internal const uint FindPathOperation = 1, FindPathToAnyOperation = 2;
    internal const uint Blocked = 1;
    private const int Least = int.MinValue, Most = int.MaxValue, LimitRegion = Most / 64;
    private const uint WallN = 2, WallE = 4, WallS = 8, WallW = 16;

    internal static TileCommand[] Cases() =>
    [
        Case(17001, FindPathOperation, 2,
            [
                Find(new(10, 10, 7), 1, 0, 1, new(10, 10, -3)),
                Find(new(500, 500, 0), 9, 1, 2, new(500, 500, 0)),
                Find(new(10, 10, 0), 1, 1, 3, new(12, 10, 0)),
                Find(new(30, 30, 1), 1, 1, 3, new(32, 30, 1)),
                Find(new(20, 20, 1), 1, 1, 4, new(23, 20, 1)),
                Find(new(20, 20, 1), 1, 2, 4, new(23, 20, 1)),
                Find(new(10, 10, 1), 1, 0, 1, new(11, 10, 1)),
                Find(new(500, 500, 1), 1, -1, 1, new(501, 500, 1)),
            ],
            Origin(Flag(0, 11, 10, Blocked), Flag(1, 30, 30, Blocked), Flag(1, 22, 21, Blocked))),
        Case(17002, FindPathToAnyOperation, 1,
            [
                FindAny(new(10, 10, 0), 0, 1, 1, new(11, 10, 0), new(10, 10, 5), new(10, 10, 0)),
                FindAny(new(10, 10, 0), 0, 0, 1, new(11, 10, 0), new(10, 10, 5), new(10, 10, 0)),
                FindAny(new(20, 20, 0), 0, -1, 1, new(900, 900, 0), new(20, 20, 0)),
                FindAny(new(500, 500, 0), 0, 1, 1, new Tile(500, 500, 0)),
                FindAny(new(10, 10, 0), 0, 0, 1, new Tile(11, 10, 0)),
                FindAny(new(10, 10, 0), 0, 0, 1, new Tile(900, 900, 0)),
            ],
            Origin(Flag(0, 20, 20, Blocked))),
        Case(17003, FindPathToAnyOperation, 1,
            [FindAny(new(10, 10, 3), 0, 1, 1), FindAny(new(500, 500, 0), 7, 0, 2)],
            Origin()),
        Case(17004, FindPathOperation, 1,
            [
                Find(new(8, 8, 0), 0, 1, 4, new(11, 8, 0)),
                Find(new(24, 8, 0), 0, 1, 4, new(23, 7, 0)),
                Find(new(40, 8, 0), 0, 1, 2, new(42, 8, 0)),
                Find(new(8, 24, 0), 0, 1, 3, new(30, 27, 0)),
                Find(new(24, 24, 0), 0, 1, 2, new(Least, Most, 0)),
                Find(new(40, 24, 0), 0, 1, 3, new(43, 24, 0)),
                Find(new(40, 24, 0), 0, 2, 3, new(43, 24, 0)),
                Find(new(500, 500, 0), 0, 1, 1, new(501, 500, 0)),
            ],
            Origin(Obstacles())),
        Case(17005, FindPathToAnyOperation, 1,
            [
                FindAny(new(8, 8, 0), 0, 1, 4, new Tile(11, 8, 0)),
                FindAny(new(8, 8, 0), 0, 1, 4, new(11, 8, 0), new(900, 900, 0), new(12, 8, 0)),
                FindAny(new(24, 24, 0), 0, 1, 2, new(Least, Least, 0), new(Most, Most, 0), new(27, 24, 0)),
                FindAny(new(40, 8, 0), 0, 1, 2, new Tile(41, 8, 0)),
                FindAny(new(40, 24, 0), 0, 1, 3, new Tile(43, 24, 0)),
                FindAny(new(40, 24, 0), 0, 2, 3, new Tile(43, 24, 0)),
                FindAny(new(500, 500, 0), 0, 1, 1, new Tile(501, 500, 0)),
            ],
            Origin(Obstacles())),
        Case(17006, FindPathOperation, 1,
            [
                Find(new(Least + 1, Least + 1, 0), 0, 1, 1, new(Most, Least + 150001, 0)),
                Find(new(Most - 2, Most - 2, 0), 0, 1, 1, new(Least, Most - 150002, 0)),
                Find(new(Least + 1, Least + 1, 0), 0, 1, 1, new(Most, Most, 0)),
            ],
            Limits()),
        Case(17007, FindPathToAnyOperation, 1, EqualGoals(false), Origin()),
        Case(17008, FindPathToAnyOperation, 1, EqualGoals(true), Origin()),
        Case(17009, FindPathOperation, 1, DirectSteps(), Origin()),
        Case(17010, FindPathOperation, 1, DirectSteps(), Origin(),
            Origin(Flag(0, 12, 9, WallW), Flag(0, 12, 10, WallW), Flag(0, 12, 11, WallW))),
        Case(17011, FindPathToAnyOperation, 1, TiedGoals(), Origin()),
        Case(17012, FindPathToAnyOperation, 1, TiedGoals(), Origin(),
            Origin(Flag(0, 23, 20, Blocked), Flag(0, 19, 19, WallS), Flag(0, 20, 19, WallS), Flag(0, 21, 19, WallS))),
    ];

    internal static TileRow[] Evaluate(in TileCommand input)
    {
        int at = 0;
        uint operation = MapOracle.Next(input, ref at);
        if (operation != FindPathOperation && operation != FindPathToAnyOperation) throw new InvalidOperationException();
        int planeCount = (int)MapOracle.Next(input, ref at), queryCount = (int)MapOracle.Next(input, ref at), queries = at;
        for (int i = 0; i < queryCount; i++) Skip(operation, input, ref at);

        var map = new MovementOracle.Map(new Dictionary<MapOracle.RegionCoord, ushort[][]>(), planeCount);
        var rows = new List<TileRow>();
        while (at < input.Payload.Length)
        {
            MapOracle.Apply(input, ref at, map.Regions, planeCount);
            for (int i = 0, from = queries; i < queryCount; i++)
            {
                TileRow[] answer = Answer(map, operation, input, ref from);
                for (int row = 0; row < answer.Length; row++) rows.Add(answer[row]);
            }
        }
        return rows.ToArray();
    }

    private static void Skip(uint operation, in TileCommand input, ref int at)
    {
        at += 6 * sizeof(uint);
        int goals = operation == FindPathOperation ? 1 : (int)MapOracle.Next(input, ref at);
        at += goals * 3 * sizeof(uint);
    }

    private static TileRow[] Answer(MovementOracle.Map map, uint operation, in TileCommand input, ref int at)
    {
        bool single = operation == FindPathOperation;
        Query query = NextQuery(input, single, ref at);
        try
        {
            int goalIndex = -1;
            Counters counters;
            Found found = single
                ? FindPath(map, query.Plane, query.Start, query.Goals[0], query.AgentSize, query.MaxRadius, out counters)
                : FindPathToAny(map, query.Plane, query.Start, query.Goals, query.AgentSize, query.MaxRadius, out counters, out goalIndex);
            return Rows(found, counters, single, goalIndex);
        }
        catch (Exception error)
        {
            return TileOutcomeRows.Failure(error);
        }
    }

    private static TileRow[] Rows(Found found, Counters counters, bool single, int goalIndex)
    {
        var rows = new TileRow[8 + 3 * found.Tiles.Length];
        rows[0] = new(1, TileFieldType.Bool, found.Reached ? 1u : 0u);
        rows[1] = new(2, TileFieldType.I32, (uint)goalIndex, Present: !single);
        rows[2] = new(3, TileFieldType.I32, (uint)found.End.X);
        rows[3] = new(4, TileFieldType.I32, (uint)found.End.Z);
        rows[4] = new(5, TileFieldType.I32, (uint)found.End.Plane);
        rows[5] = new(6, TileFieldType.I64, (ulong)counters.CellsExpanded);
        rows[6] = new(7, TileFieldType.I32, (uint)counters.SearchesRun);
        rows[7] = new(8, TileFieldType.U32, (uint)found.Tiles.Length);
        for (int i = 0; i < found.Tiles.Length; i++)
        {
            rows[8 + 3 * i] = new(9, TileFieldType.I32, (uint)found.Tiles[i].X);
            rows[9 + 3 * i] = new(10, TileFieldType.I32, (uint)found.Tiles[i].Z);
            rows[10 + 3 * i] = new(11, TileFieldType.I32, (uint)found.Tiles[i].Plane);
        }
        return rows;
    }

    private static Found FindPath(MovementOracle.Map map, int plane, Tile start, Tile goal, int agentSize, int maxRadius, out Counters counters)
    {
        counters = default;
        RequireRadius(maxRadius);
        RequireRepresentableWindow(start, maxRadius);
        if (start.X == goal.X && start.Z == goal.Z) return new([], true, new(start.X, start.Z, plane));

        Window window = Open(start, maxRadius);
        int endIndex = Flood(map, plane, agentSize, window, new(null, goal), out _, out counters);
        bool reached = endIndex >= 0;
        if (!reached) endIndex = NearestReachable(window, goal);
        return Rebuild(window, endIndex, reached, start, plane);
    }

    private static int NearestReachable(Window w, Tile goal)
    {
        int best = -1, bestDist = int.MaxValue;
        UInt128 bestSq = UInt128.MaxValue;
        for (int i = 0; i < w.Cells; i++)
        {
            if (w.Dist[i] < 0) continue;
            long ex = (long)w.OriginX + i % w.Side - goal.X;
            long ez = (long)w.OriginZ + i / w.Side - goal.Z;
            ulong ax = (ulong)Math.Abs(ex), az = (ulong)Math.Abs(ez);
            UInt128 sq = (UInt128)ax * ax + (UInt128)az * az;
            if (sq < bestSq || (sq == bestSq && w.Dist[i] < bestDist))
            {
                best = i; bestSq = sq; bestDist = w.Dist[i];
            }
        }
        return best;
    }

    internal static Query NextQuery(in TileCommand input, bool single, ref int at)
    {
        Tile start = NextTile(input, ref at);
        int plane = (int)MapOracle.Next(input, ref at), agentSize = (int)MapOracle.Next(input, ref at), maxRadius = (int)MapOracle.Next(input, ref at);
        var goals = new Tile[single ? 1 : (int)MapOracle.Next(input, ref at)];
        for (int i = 0; i < goals.Length; i++) goals[i] = NextTile(input, ref at);
        return new(start, plane, agentSize, maxRadius, goals);
    }

    private static Tile NextTile(in TileCommand input, ref int at)
    {
        int x = (int)MapOracle.Next(input, ref at), z = (int)MapOracle.Next(input, ref at);
        return new(x, z, (int)MapOracle.Next(input, ref at));
    }

    /// <summary>Goals at one distance on open ground, in one order and then the reverse, beside nearer, farther and repeated ones.</summary>
    private static uint[][] EqualGoals(bool reversed)
    {
        Tile east = new(23, 20, 4), west = new(17, 20, 0), north = new(20, 22, 0), farEast = new(25, 20, 0);
        return
        [
            Ordered(reversed, east, west),
            Ordered(reversed, new(21, 21, 0), new(19, 20, 0)),
            Ordered(reversed, east, north, west),
            Ordered(reversed, east, east, west),
            Ordered(reversed, farEast, west, west),
        ];
    }

    private static uint[] Ordered(bool reversed, params Tile[] goals)
    {
        var list = new Tile[goals.Length];
        for (int i = 0; i < goals.Length; i++) list[i] = goals[reversed ? goals.Length - 1 - i : i];
        return FindAny(new(20, 20, 0), 0, 1, 5, list);
    }

    private static uint[][] DirectSteps() =>
    [
        Find(new(10, 10, 0), 0, 1, 4, new(13, 10, 0)),
        Find(new(10, 10, 0), 0, 2, 4, new(13, 10, 0)),
        Find(new(10, 10, 0), 0, 1, 4, new(10, 13, 0)),
    ];

    private static uint[][] TiedGoals() =>
    [
        FindAny(new(20, 20, 0), 0, 1, 4, new(23, 20, 0), new(17, 20, 0)),
        FindAny(new(20, 20, 0), 0, 1, 4, new(20, 17, 0), new(20, 23, 0)),
        FindAny(new(20, 20, 0), 0, 1, 4, new Tile(23, 20, 0)),
        FindAny(new(20, 20, 0), 0, 1, 4, new(17, 20, 0), new(20, 23, 0)),
    ];

    /// <summary>Two blocked goals, a start walled on all four sides and a one tile gap in a blocked column.</summary>
    private static uint[][] Obstacles() =>
    [
        Flag(0, 11, 8, Blocked), Flag(0, 23, 7, Blocked), Flag(0, 40, 8, WallN | WallE | WallS | WallW),
        Flag(0, 42, 21, Blocked), Flag(0, 42, 22, Blocked), Flag(0, 42, 23, Blocked),
        Flag(0, 42, 25, Blocked), Flag(0, 42, 26, Blocked), Flag(0, 42, 27, Blocked), Flag(0, 42, 28, Blocked),
    ];

    internal static uint[] Origin(params uint[][] flags) =>
        MapOracle.Patch([], [MapOracle.Region(0, 0, flags)], [MapOracle.Key(0, 0)]);

    /// <summary>Open ground in the two regions at the signed limits of both axes.</summary>
    internal static uint[] Limits() =>
        MapOracle.Patch([], [MapOracle.Region(-LimitRegion - 1, -LimitRegion - 1), MapOracle.Region(LimitRegion, LimitRegion)],
            [MapOracle.Key(-LimitRegion - 1, -LimitRegion - 1), MapOracle.Key(LimitRegion, LimitRegion)]);

    internal static uint[] Flag(int plane, int x, int z, uint bits) => MapOracle.Flags(plane, z, x, bits);

    internal static uint[] Find(Tile start, int plane, int size, int radius, Tile goal) =>
        MapOracle.Join([Head(start, plane, size, radius), Words(goal)]);

    internal static uint[] FindAny(Tile start, int plane, int size, int radius, params Tile[] goals)
    {
        var words = new uint[goals.Length][];
        for (int i = 0; i < goals.Length; i++) words[i] = Words(goals[i]);
        return MapOracle.Join([Head(start, plane, size, radius), MapOracle.Counted(words)]);
    }

    private static uint[] Head(Tile start, int plane, int size, int radius) =>
        [(uint)start.X, (uint)start.Z, (uint)start.Plane, (uint)plane, (uint)size, (uint)radius];

    private static uint[] Words(Tile tile) => [(uint)tile.X, (uint)tile.Z, (uint)tile.Plane];

    internal static TileCommand Case(uint step, uint operation, int planeCount, uint[][] queries, params uint[][] patches) =>
        TileOracleInput.Pathfinder(step, MapOracle.Case(step, operation, planeCount, queries, patches).Payload);
}
