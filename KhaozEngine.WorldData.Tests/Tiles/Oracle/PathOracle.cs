using System;
using System.Collections.Generic;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

/// <summary>Frozen TilePathfinder searches over a payload of queries and ordered map patches.</summary>
internal static class PathOracle
{
    internal const uint FindPathOperation = 1, FindPathToAnyOperation = 2;
    internal const uint Blocked = 1;
    private const int MaxSearchRadius = 4096, Least = int.MinValue, Most = int.MaxValue, LimitRegion = Most / 64;
    private const uint WallN = 2, WallE = 4, WallS = 8, WallW = 16;

    internal readonly record struct Tile(int X, int Z, int Plane);

    internal readonly record struct Query(Tile Start, int Plane, int AgentSize, int MaxRadius, Tile[] Goals);

    private readonly record struct Goals(Tile[]? List, Tile Single);

    private readonly record struct Found(Tile[] Tiles, bool Reached, Tile Start)
    {
        internal Tile End => Tiles.Length == 0 ? Start : Tiles[Tiles.Length - 1];
    }

    private readonly record struct Window(int[] Dist, byte[] Parent, Queue<int> Queue, int Side, int Cells,
        int OriginX, int OriginZ, int StartIndex);

    private readonly record struct Counters(long CellsExpanded, int SearchesRun);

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

    private static Found FindPathToAny(MovementOracle.Map map, int plane, Tile start, Tile[] goals, int agentSize, int maxRadius,
        out Counters counters, out int goalIndex)
    {
        counters = default;
        goalIndex = -1;
        RequireRadius(maxRadius);
        RequireRepresentableWindow(start, maxRadius);
        var origin = new Tile(start.X, start.Z, plane);
        if (goals.Length == 0) return new([], false, origin);

        Window window = Open(start, maxRadius);
        int endIndex = Flood(map, plane, agentSize, window, new(goals, default), out goalIndex, out counters);
        if (endIndex < 0) return new([], false, origin);
        if (endIndex == window.StartIndex) return new([], true, origin);
        return Rebuild(window, endIndex, true, start, plane);
    }

    internal static void RequireRadius(int maxRadius)
    {
        if (maxRadius < 1 || maxRadius > MaxSearchRadius) throw new ArgumentOutOfRangeException(nameof(maxRadius));
    }

    internal static void RequireRepresentableWindow(Tile start, int maxRadius)
    {
        long x0 = (long)start.X - maxRadius, z0 = (long)start.Z - maxRadius;
        long x1 = (long)start.X + maxRadius + 1, z1 = (long)start.Z + maxRadius + 1;
        if (x0 < int.MinValue || z0 < int.MinValue || x1 > int.MaxValue || z1 > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(start));
    }

    private static Window Open(Tile start, int maxRadius)
    {
        int side = 2 * maxRadius + 1, cells = side * side;
        var dist = new int[cells];
        for (int i = 0; i < cells; i++) dist[i] = -1;
        return new(dist, new byte[cells], new Queue<int>(), side, cells,
            start.X - maxRadius, start.Z - maxRadius, maxRadius * side + maxRadius);
    }

    private static int Flood(MovementOracle.Map map, int plane, int agentSize, Window w, Goals goals, out int goalIndex, out Counters counters)
    {
        goalIndex = -1;
        w.Dist[w.StartIndex] = 0;
        w.Queue.Enqueue(w.StartIndex);

        int[]? goalCells = goals.List is null ? null : GoalCells(goals.List, w);
        int endIndex = -1;
        long expanded = 0;
        while (w.Queue.Count > 0)
        {
            if (goalCells is not null)
            {
                int won = Winner(goalCells, w.Dist);
                if (won >= 0) { goalIndex = won; endIndex = goalCells[won]; break; }
            }

            for (int pass = w.Queue.Count; pass > 0 && endIndex < 0; pass--)
            {
                int cur = w.Queue.Dequeue();
                expanded++;
                int cx = w.OriginX + cur % w.Side, cz = w.OriginZ + cur / w.Side;
                for (byte d = 0; d < 8; d++)
                {
                    MovementOracle.Offset delta = MovementOracle.Delta(d);
                    long nextX = (long)cx + delta.Dx, nextZ = (long)cz + delta.Dz;
                    long windowX = nextX - w.OriginX, windowZ = nextZ - w.OriginZ;
                    if ((ulong)windowX >= (uint)w.Side || (ulong)windowZ >= (uint)w.Side) continue;
                    int nx = (int)nextX, nz = (int)nextZ;
                    int ni = (int)windowZ * w.Side + (int)windowX;
                    if (w.Dist[ni] >= 0) continue;
                    if (!MovementOracle.CanStep(map, cx, cz, plane, d, agentSize)) continue;
                    w.Dist[ni] = w.Dist[cur] + 1;
                    w.Parent[ni] = d;
                    if (goalCells is null && nx == goals.Single.X && nz == goals.Single.Z) { goalIndex = 0; endIndex = ni; break; }
                    w.Queue.Enqueue(ni);
                }
            }
            if (endIndex >= 0) break;
        }

        counters = new(expanded, 1);
        return endIndex;
    }

    private static int[] GoalCells(Tile[] goals, Window w)
    {
        var cells = new int[goals.Length];
        for (int i = 0; i < goals.Length; i++)
        {
            long wx = (long)goals[i].X - w.OriginX, wz = (long)goals[i].Z - w.OriginZ;
            cells[i] = wx < 0 || wx >= w.Side || wz < 0 || wz >= w.Side ? -1 : (int)(wz * w.Side + wx);
        }
        return cells;
    }

    private static int Winner(int[] goalCells, int[] dist)
    {
        int best = -1, bestDist = int.MaxValue;
        for (int i = 0; i < goalCells.Length; i++)
        {
            int cell = goalCells[i];
            if (cell < 0) continue;
            int d = dist[cell];
            if (d < 0 || d >= bestDist) continue;
            best = i;
            bestDist = d;
        }
        return best;
    }

    private static Found Rebuild(Window w, int endIndex, bool reached, Tile start, int plane)
    {
        var origin = new Tile(start.X, start.Z, plane);
        if (endIndex == w.StartIndex) return new([], false, origin);

        var reversed = new Tile[w.Cells];
        int count = 0, idx = endIndex;
        while (idx != w.StartIndex)
        {
            int x = w.OriginX + idx % w.Side, z = w.OriginZ + idx / w.Side;
            reversed[count++] = new(x, z, plane);
            MovementOracle.Offset back = MovementOracle.Delta(w.Parent[idx]);
            idx = (z - back.Dz - w.OriginZ) * w.Side + (x - back.Dx - w.OriginX);
        }
        var tiles = new Tile[count];
        for (int i = 0; i < count; i++) tiles[i] = reversed[count - 1 - i];
        return new(tiles, reached, origin);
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
