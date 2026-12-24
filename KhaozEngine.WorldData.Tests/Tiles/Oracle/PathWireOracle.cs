using System;
using System.Collections.Generic;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

/// <summary>What each frozen search allocates for its window, with the searches at the limits of a window and over an opened route.</summary>
internal static class PathWireOracle
{
    internal const uint First = 17100, SizePathOperation = 3, SizePathToAnyOperation = 4;
    private const int MaxSearchRadius = 4096, Least = int.MinValue, Most = int.MaxValue;

    internal static TileCommand[] Cases() =>
    [
        PathOracle.Case(17100, SizePathOperation, 1,
            [
                One(1, 1, new(11, 10, 0)), One(1, 64, new(11, 10, 0)), One(1, MaxSearchRadius, new(11, 10, 0)),
                One(0, MaxSearchRadius, new(10, 10, 3)), One(0, MaxSearchRadius, new(11, 10, 0)), One(0, 0, new(11, 10, 0)),
            ],
            PathOracle.Origin()),
        PathOracle.Case(17101, SizePathToAnyOperation, 1,
            [
                Any(1, 1, new PathOracle.Tile(11, 10, 0)),
                Any(1, MaxSearchRadius, new(11, 10, 0), new(9000, 9000, 0), new(11, 10, 0)),
                Any(0, MaxSearchRadius),
                Any(0, MaxSearchRadius, new(11, 10, 0), new(10, 10, 3)),
                Any(0, MaxSearchRadius, new PathOracle.Tile(11, 10, 0)),
                Any(1, MaxSearchRadius + 1),
            ],
            PathOracle.Origin()),
        PathOracle.Case(17102, PathOracle.FindPathOperation, 1,
            [
                One(1, 1, new(10, 10, 0)), One(1, MaxSearchRadius, new(10, 10, 0)), One(1, 0, new(10, 10, 0)),
                One(1, -1, new(10, 10, 0)), One(1, MaxSearchRadius + 1, new(10, 10, 0)),
                One(1, Least, new(10, 10, 0)), One(1, Most, new(10, 10, 0)), One(0, 0, new(11, 10, 0)),
                PathOracle.Find(new(Least, Most, 0), 0, 1, MaxSearchRadius + 1, new(Least, Most, 0)),
            ],
            PathOracle.Origin()),
        PathOracle.Case(17103, PathOracle.FindPathOperation, 1, Edges(false), PathOracle.Limits()),
        PathOracle.Case(17104, PathOracle.FindPathToAnyOperation, 1, Edges(true), PathOracle.Limits()),
        PathOracle.Case(17105, PathOracle.FindPathOperation, 1, PastTheBlock(), Blocked()),
        PathOracle.Case(17106, PathOracle.FindPathOperation, 1, PastTheBlock(), Blocked(), PathOracle.Origin()),
    ];

    internal static TileRow[] Evaluate(in TileCommand input)
    {
        int at = 0;
        uint operation = MapOracle.Next(input, ref at);
        if (operation == PathOracle.FindPathOperation || operation == PathOracle.FindPathToAnyOperation) return PathOracle.Evaluate(input);
        if (operation != SizePathOperation && operation != SizePathToAnyOperation) throw new InvalidOperationException();
        bool single = operation == SizePathOperation;
        int planeCount = (int)MapOracle.Next(input, ref at);
        var queries = new PathOracle.Query[(int)MapOracle.Next(input, ref at)];
        for (int i = 0; i < queries.Length; i++) queries[i] = PathOracle.NextQuery(input, single, ref at);

        var map = new MovementOracle.Map(new Dictionary<MapOracle.RegionCoord, ushort[][]>(), planeCount);
        var rows = new List<TileRow>();
        while (at < input.Payload.Length)
        {
            MapOracle.Apply(input, ref at, map.Regions, planeCount);
            for (int i = 0; i < queries.Length; i++)
            {
                TileRow[] answer = Sizes(map, queries[i], single);
                for (int row = 0; row < answer.Length; row++) rows.Add(answer[row]);
            }
        }
        return rows.ToArray();
    }

    /// <summary>FindPath and FindPathToAny up to their first step, with the arrays counted instead of allocated.</summary>
    private static TileRow[] Sizes(MovementOracle.Map map, PathOracle.Query query, bool single)
    {
        try
        {
            PathOracle.RequireRadius(query.MaxRadius);
            PathOracle.RequireRepresentableWindow(query.Start, query.MaxRadius);
            bool arrived = false;
            for (int i = 0; i < query.Goals.Length; i++)
                if (query.Goals[i].X == query.Start.X && query.Goals[i].Z == query.Start.Z) arrived = true;
            if (single ? arrived : query.Goals.Length == 0) return Rows(0, 0);

            int side = 2 * query.MaxRadius + 1, cells = side * side;
            // A listed start wins before the first step. Any other search asks from the start to its west neighbour.
            if (!arrived) MovementOracle.CanStep(map, query.Start.X, query.Start.Z, query.Plane, 0, query.AgentSize);
            return Rows(cells, single ? 0 : query.Goals.Length);
        }
        catch (Exception error)
        {
            return TileOutcomeRows.Failure(error);
        }
    }

    /// <summary>Distances, parents, queue and goal cells. The queue takes each cell at most once.</summary>
    private static TileRow[] Rows(int cells, int goals) =>
    [
        new(1, TileFieldType.U32, (uint)cells), new(2, TileFieldType.U32, (uint)cells),
        new(3, TileFieldType.U32, (uint)cells), new(4, TileFieldType.U32, (uint)goals),
    ];

    private static uint[] One(int size, int radius, PathOracle.Tile goal) => PathOracle.Find(new(10, 10, 0), 0, size, radius, goal);

    private static uint[] Any(int size, int radius, params PathOracle.Tile[] goals) => PathOracle.FindAny(new(10, 10, 0), 0, size, radius, goals);

    /// <summary>The last start that fits on both axes, then one tile past it on each, at both ends of the range and both ends of the radius.</summary>
    private static uint[][] Edges(bool ordered)
    {
        const int far = MaxSearchRadius;
        return
        [
            Edge(ordered, Least + 1, Least + 1, 1, 1), Edge(ordered, Least, Least + 1, 1, 0), Edge(ordered, Least + 1, Least, 1, 0),
            Edge(ordered, Most - 2, Most - 2, 1, 1), Edge(ordered, Most - 1, Most - 2, 1, 0), Edge(ordered, Most - 2, Most - 1, 1, 0),
            Edge(ordered, Least + far, Least + far, far, 0), Edge(ordered, Least + far - 1, Least + far, far, 0),
            Edge(ordered, Least + far, Least + far - 1, far, 0),
            Edge(ordered, Most - far - 1, Most - far - 1, far, 0), Edge(ordered, Most - far, Most - far - 1, far, 0),
            Edge(ordered, Most - far - 1, Most - far, far, 0),
        ];
    }

    /// <summary>Northeast by one tile, or a search that opens no window: the start itself, or an empty list.</summary>
    private static uint[] Edge(bool ordered, int x, int z, int radius, int step)
    {
        PathOracle.Tile start = new(x, z, 0), goal = new(x + step, z + step, 0);
        if (!ordered) return PathOracle.Find(start, 0, 1, radius, goal);
        return step == 0 ? PathOracle.FindAny(start, 0, 1, radius) : PathOracle.FindAny(start, 0, 1, radius, goal);
    }

    private static uint[][] PastTheBlock() =>
    [
        PathOracle.Find(new(20, 20, 0), 0, 1, 4, new(23, 20, 0)),
        PathOracle.Find(new(20, 20, 0), 0, 1, 4, new(22, 21, 0)),
    ];

    private static uint[] Blocked() => PathOracle.Origin(PathOracle.Flag(0, 22, 20, PathOracle.Blocked));
}
