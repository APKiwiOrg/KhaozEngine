using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Tests.WorldData.TilePathRows;
using static KhaozEngine.Tests.WorldData.TilePathWireParityTests;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Runs native searches in managed arrays and compares them with the oracle and with the shipping TilePathfinder.</summary>
[Collection("AllocSensitive")]
public sealed class TilePathBridgeTests
{
    private const int LargestRadius = TilePathfinder.MaxSearchRadius;

    private static readonly TileCoord Start = new(20, 20, 0), Goal = new(23, 20, 0);
    private static readonly Query Walk = new(false, Start, 0, 1, 4, [Goal]);

    private static TileCollisionMap Ground(params (int X, int Z)[] blocked)
    {
        var map = new TileCollisionMap(1);
        map.EnsureRegion(Start.Region);
        foreach ((int x, int z) in blocked) map.Or(x, z, 0, TileCollisionFlags.Blocked);
        return map;
    }

    internal static TilePath Native(TileCollisionMap map, Query query, TilePathWorkspace? scratch, out int goalIndex)
    {
        using var read = TileMapReads.Read(map);
        return Native(read, query, scratch, out goalIndex);
    }

    internal static TilePath Native(in TileMapRead read, Query query, TilePathWorkspace? scratch, out int goalIndex) =>
        TilePathAdapter.Search(read, query.Plane, query.Start, query.Goals, query.Ordered, query.BodySize, query.Radius, scratch, out goalIndex);

    /// <summary>The arrays and the record of a workspace, for a read outside the adapter.</summary>
    private static LentScratch Lend(TilePathWorkspace scratch) => new()
    {
        Distances = scratch.Distances, Parents = scratch.Parents, Queue = scratch.Queue, GoalCells = scratch.GoalCells,
        Active = scratch.Active, Used = scratch.Used,
    };

    [NativeFact]
    public void ScratchKeepsPriorPathsAndCumulativeCounters()
    {
        var map = Ground((22, 19), (22, 20));
        using var before = TileMapReads.Read(map);
        var original = before.Copy();
        var scratch = new TilePathWorkspace { Distances = new int[49], Parents = new byte[49], Queue = new int[49] };
        List<(IReadOnlyList<TileCoord> Tiles, TileCoord[] Expected)> returned = [];
        long expanded = 0;
        int searches = 0, capacity = 49;
        Query[] queries =
        [
            Walk,
            Walk with { Ordered = true, Radius = 2, Goals = [new(900, 900, 0), new(18, 22, 5), new(19, 18, 0)] },
            Walk with { Ordered = true, Radius = 64, Goals = [] },
            Walk with { Radius = 1, Goals = [new(22, 20, 0)] },
            Walk with { Radius = 64, Goals = [Start with { Plane = 3 }] },
            Walk with { Ordered = true, Radius = 3, Goals = [new(900, 900, 0), new(22, 20, 0)] },
            Walk with { Ordered = true, Radius = 2, Goals = [Goal, Start] },
        ];
        foreach (var query in queries) Check(before, original, query);

        map.Or(22, 21, 0, TileCollisionFlags.Blocked);
        using var after = TileMapReads.Read(map);
        foreach (var query in queries)
        {
            Check(after, map, query);
            Check(before, original, query);
        }
        Assert.NotEqual(returned[0].Expected, returned[queries.Length].Expected);

        void Check(in TileMapRead read, TileCollisionMap live, Query query)
        {
            Count(query, live, out var expected, out int winner);
            AssertSame(expected, winner, Native(read, query, null, out int fresh), fresh);
            var path = Native(read, query, scratch, out int reused);
            AssertSame(expected, winner, path, reused);
            Assert.Equal((expanded, searches, capacity), (scratch.CellsExpanded, scratch.SearchesRun, scratch.Capacity));
            returned.Add((path.Tiles, [.. expected.Tiles]));
            foreach (var (tiles, rows) in returned) Assert.Equal(rows, tiles);
        }

        // Adds what the shipping search does to a new scratch.
        void Count(Query query, TileCollisionMap live, out TilePath expected, out int winner)
        {
            var control = new TilePathfinderScratch();
            expected = query.Live(live, control, out winner);
            if (!query.Ordered && expected.Reached) winner = 0;
            expanded += control.CellsExpanded;
            searches += control.SearchesRun;
            capacity = Math.Max(capacity, control.Capacity);
        }
    }

    internal static void AssertSame(TilePath expected, int winner, TilePath actual, int goalIndex)
    {
        Assert.Equal((expected.Reached, expected.End, winner), (actual.Reached, actual.End, goalIndex));
        Assert.Equal(expected.Tiles, actual.Tiles);
    }

    [NativeFact]
    public void PathStepsAnswerAsTheOracleExceptTheLargestWindow()
    {
        foreach (var command in (TileCommand[])[.. PathOracle.Cases(), .. PathWireOracle.Cases()])
        {
            using var payload = new BinaryReader(new MemoryStream(command.Payload));
            Query[] queries = Open(payload, out var map, out bool sized);
            var scratch = new TilePathWorkspace();
            List<TileRow> fresh = [], reused = [];
            while (payload.BaseStream.Position < payload.BaseStream.Length)
            {
                TileMapParityTests.Apply(payload, map);
                foreach (var query in queries)
                {
                    fresh.AddRange(sized ? Grown(map, query) : AdapterRows(map, new(), query));
                    if (!sized) reused.AddRange(AdapterRows(map, scratch, query));
                }
            }
            TileOracleTests.AssertRows(command, [.. fresh]);
            if (!sized) TileOracleTests.AssertRows(command, [.. reused]);
        }

        // What one search makes an empty scratch hold.
        static TileRow[] Grown(TileCollisionMap map, Query query)
        {
            // The largest window takes 604 MB here, so its search runs in the default one and only its cells are counted.
            bool counted = query.Radius == LargestRadius;
            var scratch = new TilePathWorkspace();
            TileRow[]? failure = null;
            try
            {
                Native(map, counted ? query with { Radius = TilePathfinder.DefaultMaxRadius } : query, scratch, out _);
            }
            catch (ArgumentOutOfRangeException error)
            {
                failure = TileOutcomeRows.Failure(error);
            }
            int cells = scratch.Capacity, goals = scratch.GoalCells.Length;
            Assert.Equal((cells, cells), (scratch.Parents.Length, scratch.Queue.Length));
            if (failure is null) return Sizes((uint)(counted && cells != 0 ? (2 * LargestRadius + 1) * (2 * LargestRadius + 1) : cells), (uint)goals);
            Assert.Equal((0, 0), (cells, goals));
            return failure;
        }
    }

    [NativeFact]
    public void SearchesWithoutAWindowTakeANewIdAndRefusedOnesChangeNothing()
    {
        var map = Ground();
        var scratch = new TilePathWorkspace();
        Query home = Walk with { BodySize = 0, Radius = LargestRadius, Goals = [Start] }, nowhere = home with { Ordered = true, Goals = [] };
        Native(map, home, scratch, out _);
        Native(map, nowhere, scratch, out _);
        Assert.Equal((0, 0, 0, 0), (scratch.Capacity, scratch.Parents.Length, scratch.Queue.Length, scratch.GoalCells.Length));

        TileCoord[] steps = [.. Native(map, Walk with { Ordered = true, Goals = [new(900, 900, 0), Goal] }, scratch, out _).Tiles];
        var held = Held();
        var walked = (new khaoz_tiles_path_result { path = scratch.Active }, steps);
        AssertRead(Lend(scratch), walked);
        foreach (bool ordered in (bool[])[false, true])
        {
            var query = Walk with { Ordered = ordered };
            foreach (var refused in (Query[])[query with { BodySize = 0 }, query with { Radius = 0 }, query with { Radius = LargestRadius + 1 },
                query with { Start = Start with { X = int.MaxValue }, Radius = 64 }])
            {
                string? parameter = Assert.Throws<ArgumentOutOfRangeException>(() => refused.Live(map, new(), out _)).ParamName;
                Assert.Equal(parameter, Assert.Throws<ArgumentOutOfRangeException>(() => Native(map, refused, scratch, out _)).ParamName);
                AssertHeld();
            }
        }
        // A bad window throws the exception of the managed search, before the goals are copied and the arrays are pinned.
        var many = Walk with { Ordered = true, Goals = new TileCoord[100_000] };
        foreach (var refused in (Query[])[many with { Radius = 0 }, many with { Start = Start with { X = int.MaxValue } }])
        {
            object? value = Assert.Throws<ArgumentOutOfRangeException>(() => refused.Live(map, new(), out _)).ActualValue;
            long allocated = AllocationMeasurement.Measure("a refused search of 100,000 goals", () =>
                Assert.Equal(value, Assert.Throws<ArgumentOutOfRangeException>(() => Native(map, refused, scratch, out _)).ActualValue));
            Assert.True(allocated < many.Goals.Length, $"allocated {allocated} bytes, less than one for each goal expected");
            AssertHeld();
        }
        foreach (TileCoord[] goals in (TileCoord[][])[[], [Goal, Goal]])
            Assert.Equal("goals", Assert.Throws<ArgumentException>(() => Native(map, Walk with { Goals = goals }, scratch, out _)).ParamName);
        var ended = TileMapReads.Read(map);
        ended.Dispose();
        TileMapReads.Refused<ObjectDisposedException>(ended, read => Native(read, home, scratch, out _));
        TileMapReads.Refused<ObjectDisposedException>(default, read => Native(read, home, scratch, out _));
        AssertHeld();

        foreach (var query in (Query[])[home, nowhere])
        {
            var last = scratch.Active;
            Native(map, query, scratch, out _);
            AssertUnread(KHAOZ_ERROR_STALE_HANDLE, Lend(scratch), new() { path = last });
            AssertRead(Lend(scratch), (new() { path = scratch.Active }, []));
        }
        Assert.Equal(held, Held());

        (int[], byte[], int[], int[], long, int) Held() =>
            (scratch.Distances, scratch.Parents, scratch.Queue, scratch.GoalCells, scratch.CellsExpanded, scratch.SearchesRun);

        void AssertHeld()
        {
            Assert.Equal(held, Held());
            AssertRead(Lend(scratch), walked);
        }
    }

    [NativeFact]
    public void FailedReadsReleaseTheArraysAndTheNextSearchStartsClean()
    {
        var map = Ground();
        var scratch = new TilePathWorkspace();
        var first = Native(map, Walk, scratch, out _);
        TileCoord[] steps = [.. first.Tiles];
        long expanded = scratch.CellsExpanded;
        FailRead(map, scratch);

        // The search itself had finished, so it counts, as it does before the shipping one rebuilds its walk.
        Assert.Equal((2 * expanded, 2, 81), (scratch.CellsExpanded, scratch.SearchesRun, scratch.Capacity));
        Assert.Equal(steps, first.Tiles);
        AssertSame(first, 0, Native(map, Walk, scratch, out int next), next);

        // What a search that fails in the middle leaves: no id and arrays in any state.
        scratch.Active = default;
        Array.Fill(scratch.Distances, 7);
        Array.Fill(scratch.Parents, (byte)9);
        Array.Fill(scratch.Queue, -5);
        AssertSame(first, 0, Native(map, Walk, scratch, out next), next);
        Assert.NotEqual(0UL, scratch.Active.search);

        var abandoned = Abandon(map);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.All(abandoned, array => Assert.False(array.IsAlive));

        [MethodImpl(MethodImplOptions.NoInlining)]
        static WeakReference[] Abandon(TileCollisionMap map)
        {
            var scratch = new TilePathWorkspace();
            Native(map, Walk with { Ordered = true }, scratch, out _);
            FailRead(map, scratch);
            return [new(scratch.Distances), new(scratch.Parents), new(scratch.Queue), new(scratch.GoalCells)];
        }

        static void FailRead(TileCollisionMap map, TilePathWorkspace scratch)
        {
            // One step short of the goal, in a window of nine by nine tiles.
            const int cell = 4 * 9 + 4 + 2;
            long idle = PinnedObjects(), pinned = 0;
            scratch.BeforeReadForTests = () =>
            {
                pinned = PinnedObjects();
                scratch.Parents[cell] = (byte)TileDirections.All.Count;
            };
            Assert.Throws<InvalidOperationException>(() => Native(map, Walk, scratch, out _));
            scratch.BeforeReadForTests = null;
            // The window arrays and the queue are three. One less leaves room for a pin that the test host drops meanwhile.
            Assert.True(pinned - idle >= 2, $"{pinned} objects were pinned before the read, {idle} without a search");
        }

        static long PinnedObjects()
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            return GC.GetGCMemoryInfo(GCKind.FullBlocking).PinnedObjectsCount;
        }
    }

    [NativeFact]
    public void WarmScratchStopsAllocatingTheSearchArrays()
    {
        const int calls = 16;
        var map = Ground((22, 19), (22, 20), (22, 21));
        var far = new Query(false, new(5, 5, 0), 0, 1, 64, [new(40, 40, 0)]);
        Query[] queries = [far, far with { Ordered = true, Goals = [new(900, 900, 0), .. far.Goals] }];
        var scratch = new TilePathWorkspace();
        foreach (var query in queries)
        {
            Native(map, query, null, out _);
            Native(map, query, scratch, out _);
        }
        long fresh = AllocationMeasurement.Measure($"{calls} native searches in new scratch", () => Run(null));
        long pooled = AllocationMeasurement.Measure($"{calls} native searches in one scratch", () => Run(scratch));
        Assert.True(fresh > calls * 64 * 1024, $"new scratch allocated {fresh} bytes, expected the window arrays");
        Assert.True(pooled * 10 < fresh, $"one scratch allocated {pooled} bytes against {fresh} in new scratch");

        void Run(TilePathWorkspace? held)
        {
            using var read = TileMapReads.Read(map);
            for (int i = 0; i < calls; i++) Native(read, queries[i % 2], held, out _);
        }
    }
}
