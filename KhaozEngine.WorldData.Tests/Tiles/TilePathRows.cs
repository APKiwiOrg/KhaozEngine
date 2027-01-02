using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Native.Interop.khaoz_tiles_path_mode;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Replays Pathfinder steps through the shipping TilePathfinder and through the two native path exports.</summary>
internal static unsafe class TilePathRows
{
    /// <summary>One search. Goals holds the single goal when the search is not ordered.</summary>
    internal sealed record Query(bool Ordered, TileCoord Start, int Plane, int BodySize, int Radius, TileCoord[] Goals)
    {
        /// <summary>Runs the shipping search, which throws what the managed call throws.</summary>
        internal TilePath Live(TileCollisionMap map, TilePathfinderScratch scratch, out int goalIndex)
        {
            goalIndex = -1;
            return Ordered
                ? TilePathfinder.FindPathToAny(map, Plane, Start, Goals, BodySize, Radius, scratch, out goalIndex)
                : TilePathfinder.FindPath(map, Plane, Start, Goals[0], BodySize, Radius, scratch);
        }
    }

    private delegate TilePath Search(out int goalIndex);

    internal readonly record struct Answer(int Status, khaoz_tiles_path_requirements Required, khaoz_tiles_path_result Result,
        khaoz_tiles_product_outcome Outcome, khaoz_tiles_refusal Refusal);

    /// <summary>Managed arrays that each call pins and lends to the path exports.</summary>
    internal sealed class LentScratch
    {
        internal int[] Distances = [], Queue = [], GoalCells = [];
        internal byte[] Parents = [];
        internal khaoz_tiles_path_record Active;
        internal khaoz_tiles_path_requirements Used;

        /// <summary>Sizes the search, grows the arrays to it, runs it and reads the walk back.</summary>
        internal TileCoord[] Search(ulong lease, khaoz_tiles_read_context context, Query query, out Answer answer)
        {
            answer = Find(lease, context, query);
            if (answer.Status == (int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY)
            {
                Grow(ref Distances, answer.Required.distances);
                Grow(ref Parents, answer.Required.parents);
                Grow(ref Queue, answer.Required.queue);
                Grow(ref GoalCells, answer.Required.goal_cells);
                answer = Find(lease, context, query);
            }
            TileNativeRefusal.ThrowIfFailed(answer.Status, answer.Refusal);
            if (answer.Outcome.kind != 0) return [];
            var steps = new khaoz_tiles_tile_coord[answer.Result.path.length];
            Assert.Equal((int)KHAOZ_OK, Read(answer.Result, steps, out var counts));
            Assert.Equal(((uint)steps.Length, (uint)steps.Length), (counts.steps_written, counts.steps_required));
            return [.. steps.Select(step => new TileCoord(step.x, step.z, step.plane))];

            static void Grow<T>(ref T[] array, uint count)
            {
                if (array.Length < count) array = new T[count];
            }
        }

        internal Answer Find(ulong lease, khaoz_tiles_read_context context, Query query, bool goalsInQueue = false)
        {
            khaoz_tiles_tile_coord[] goals = query.Ordered ? [.. query.Goals.Select(Wire)] : [];
            fixed (khaoz_tiles_tile_coord* list = goals)
            fixed (int* distances = Distances, queue = Queue, goalCells = GoalCells)
            fixed (byte* parents = Parents)
            {
                var request = new khaoz_tiles_path_request
                {
                    byte_size = (uint)sizeof(khaoz_tiles_path_request), abi_version = KHAOZ_NATIVE_ABI_VERSION,
                    goals = goalsInQueue ? (khaoz_tiles_tile_coord*)queue : list, goal_count = (uint)goals.Length,
                    plane = query.Plane, start = Wire(query.Start), goal = query.Ordered ? default : Wire(query.Goals[0]),
                    agent_size = query.BodySize, radius = query.Radius,
                    mode = (byte)(query.Ordered ? KHAOZ_TILES_PATH_ORDERED : KHAOZ_TILES_PATH_SINGLE),
                };
                var workspace = Lend(distances, parents, queue, goalCells);
                khaoz_tiles_path_requirements required;
                khaoz_tiles_path_result result;
                khaoz_tiles_product_outcome outcome;
                khaoz_tiles_refusal refusal;
                int status = khaoz_tiles_find_path(lease, &context, &request, &workspace, &required, &result, &outcome, &refusal);
                Active = workspace.active;
                Used = workspace.used;
                return new(status, required, result, outcome, refusal);
            }
        }

        internal int Read(khaoz_tiles_path_result result, khaoz_tiles_tile_coord[] steps, out khaoz_tiles_path_counts counts)
        {
            fixed (khaoz_tiles_tile_coord* rows = steps)
            fixed (int* distances = Distances, queue = Queue, goalCells = GoalCells)
            fixed (byte* parents = Parents)
            fixed (khaoz_tiles_path_counts* sizes = &counts)
            {
                var workspace = Lend(distances, parents, queue, goalCells);
                var buffers = new khaoz_tiles_path_buffers { steps = rows, step_capacity = (uint)steps.Length };
                khaoz_tiles_refusal refusal;
                int status = khaoz_tiles_read_path(&workspace, &result, &buffers, sizes, &refusal);
                Assert.Equal(default, refusal);
                return status;
            }
        }

        private khaoz_tiles_path_workspace Lend(int* distances, byte* parents, int* queue, int* goalCells) => new()
        {
            byte_size = (uint)sizeof(khaoz_tiles_path_workspace), abi_version = KHAOZ_NATIVE_ABI_VERSION,
            distances = distances, distance_capacity = (uint)Distances.Length, parents = parents, parent_capacity = (uint)Parents.Length,
            queue = queue, queue_capacity = (uint)Queue.Length, goal_cells = goalCells, goal_cell_capacity = (uint)GoalCells.Length,
            active = Active, used = Used,
        };

        private static khaoz_tiles_tile_coord Wire(TileCoord tile) => new() { x = tile.X, z = tile.Z, plane = tile.Plane };
    }

    internal static TileRowFrame Replay(TileCommand command)
    {
        using var payload = new BinaryReader(new MemoryStream(command.Payload));
        Query[] queries = Open(payload, out var map, out bool sized);

        // One scratch for the whole step on each side, so a small window also runs in storage that a larger one left behind.
        var scratch = new TilePathfinderScratch();
        var lent = new LentScratch();
        List<TileRow> live = [], asked = [];
        TileMapParityTests.PublishPatches(payload, map,
            () => live.AddRange(queries.SelectMany(query => sized ? LiveSizes(map, query) : LiveRows(map, scratch, query))),
            (lease, context) => asked.AddRange(queries.SelectMany(query =>
                sized ? NativeSizes(lease, context, query) : NativeRows(lease, context, lent, query))));
        TileOracleTests.AssertRows(command, [.. live]);
        return TileOracleTests.AssertRows(command, [.. asked]);
    }

    /// <summary>Reads a step up to its first patch. A sized step asks what each search needs.</summary>
    internal static Query[] Open(BinaryReader payload, out TileCollisionMap map, out bool sized)
    {
        uint operation = payload.ReadUInt32();
        if (operation is < PathOracle.FindPathOperation or > PathWireOracle.SizePathToAnyOperation)
            throw new InvalidDataException($"Unknown Pathfinder operation {operation}.");
        bool ordered = operation is PathOracle.FindPathToAnyOperation or PathWireOracle.SizePathToAnyOperation;
        sized = operation is PathWireOracle.SizePathOperation or PathWireOracle.SizePathToAnyOperation;
        map = new TileCollisionMap(payload.ReadInt32());
        return TileMapParityTests.Many(payload, () => new Query(ordered, Tile(),
            payload.ReadInt32(), payload.ReadInt32(), payload.ReadInt32(),
            ordered ? TileMapParityTests.Many(payload, Tile) : [Tile()]));

        TileCoord Tile() => new(payload.ReadInt32(), payload.ReadInt32(), payload.ReadInt32());
    }

    private static TileRow[] LiveRows(TileCollisionMap map, TilePathfinderScratch scratch, Query query)
    {
        scratch.ClearCounters();
        return Answered(query, (out int goalIndex) => query.Live(map, scratch, out goalIndex), () => (scratch.CellsExpanded, scratch.SearchesRun));
    }

    /// <summary>The rows of a search through <see cref="TilePathAdapter"/>, which has to answer as the shipping one does.</summary>
    internal static TileRow[] AdapterRows(TileCollisionMap map, TilePathWorkspace workspace, Query query)
    {
        (workspace.CellsExpanded, workspace.SearchesRun) = (0, 0);
        return Answered(query, (out int goalIndex) => TilePathBridgeTests.Native(map, query, workspace, out goalIndex),
            () => (workspace.CellsExpanded, workspace.SearchesRun));
    }

    private static TileRow[] Answered(Query query, Search search, Func<(long Expanded, int Searches)> counters)
    {
        try
        {
            TilePath path = search(out int goalIndex);
            (long expanded, int searches) = counters();
            return Rows(query, path.Reached, goalIndex, path.End, expanded, searches, path.Tiles);
        }
        catch (ArgumentOutOfRangeException error)
        {
            return TileOutcomeRows.Failure(error);
        }
    }

    private static TileRow[] NativeRows(ulong lease, khaoz_tiles_read_context context, LentScratch scratch, Query query)
    {
        TileCoord[] steps = scratch.Search(lease, context, query, out var answer);
        if (TileProductOutcome.Read(answer.Outcome).ToException() is { } error) return TileOutcomeRows.Failure(error);
        var result = answer.Result;
        var end = new TileCoord(result.path.endpoint.x, result.path.endpoint.z, result.path.plane);
        Assert.Equal(steps.Length == 0 ? query.Start with { Plane = query.Plane } : steps[^1], end);
        return Rows(query, result.reached != 0, result.goal_index, end, result.expanded_cells, (int)result.searches, steps);
    }

    private static TileRow[] Rows(Query query, bool reached, int goalIndex, TileCoord end, long expanded, int searches, IReadOnlyList<TileCoord> steps)
    {
        return
        [
            new(1, TileFieldType.Bool, reached ? 1u : 0u),
            new(2, TileFieldType.I32, (uint)goalIndex, Present: query.Ordered),
            .. Tile(3, end),
            new(6, TileFieldType.I64, (ulong)expanded),
            new(7, TileFieldType.I32, (uint)searches),
            new(8, TileFieldType.U32, (uint)steps.Count),
            .. steps.SelectMany(tile => Tile(9, tile)),
        ];

        static TileRow[] Tile(uint first, TileCoord tile) =>
        [
            new(first, TileFieldType.I32, (uint)tile.X),
            new(first + 1, TileFieldType.I32, (uint)tile.Z),
            new(first + 2, TileFieldType.I32, (uint)tile.Plane),
        ];
    }

    /// <summary>What the shipping search made its own scratch hold.</summary>
    private static TileRow[] LiveSizes(TileCollisionMap map, Query query)
    {
        // The largest window takes about 600 MB, so its search runs in the default one and only its cells are counted.
        bool counted = query.Radius == TilePathfinder.MaxSearchRadius;
        var scratch = new TilePathfinderScratch();
        try
        {
            (counted ? query with { Radius = TilePathfinder.DefaultMaxRadius } : query).Live(map, scratch, out _);
        }
        catch (ArgumentOutOfRangeException error)
        {
            return TileOutcomeRows.Failure(error);
        }
        Assert.Equal(scratch.Live.Distances.Length, scratch.Live.Parents.Length);
        int side = 2 * query.Radius + 1;
        bool opened = scratch.Capacity != 0;
        return Sizes((uint)(counted && opened ? side * side : scratch.Capacity), opened && query.Ordered ? (uint)query.Goals.Length : 0);
    }

    private static TileRow[] NativeSizes(ulong lease, khaoz_tiles_read_context context, Query query)
    {
        var answer = new LentScratch().Find(lease, context, query);
        var required = answer.Required;
        if (required.Equals(default(khaoz_tiles_path_requirements))) TileNativeRefusal.ThrowIfFailed(answer.Status, answer.Refusal);
        else Assert.Equal((int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY, answer.Status);
        if (TileProductOutcome.Read(answer.Outcome).ToException() is { } error) return TileOutcomeRows.Failure(error);
        Assert.Equal((required.distances, required.distances), (required.parents, required.queue));
        return Sizes(required.distances, required.goal_cells);
    }

    internal static TileRow[] Sizes(uint cells, uint goals) =>
    [
        new(1, TileFieldType.U32, cells), new(2, TileFieldType.U32, cells),
        new(3, TileFieldType.U32, cells), new(4, TileFieldType.U32, goals),
    ];
}
