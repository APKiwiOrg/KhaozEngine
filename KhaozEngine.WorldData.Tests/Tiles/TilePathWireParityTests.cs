using System;
using System.Linq;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Tests.WorldData.TilePathRows;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Holds native paths in managed arrays against the shipping TilePathfinder while those arrays are reused, short or damaged.</summary>
public sealed class TilePathWireParityTests
{
    private static readonly TileCoord Start = new(20, 20, 0), Goal = new(23, 20, 0);
    private static readonly Query Walk = new(true, Start, 0, 1, 4, [Goal, new(900, 900, 0)]);
    private static readonly khaoz_tiles_tile_coord Canary = new() { x = -7777, z = -7777, plane = -7777 };

    /// <summary>One open region with a few blocked tiles, live and published.</summary>
    private sealed class MirroredMap : IDisposable
    {
        private readonly TileCollisionMap _live = new(1);
        private readonly TileStoreHandle _owner, _lease;
        private readonly khaoz_tiles_read_context _context;

        internal MirroredMap(params (int X, int Z)[] blocked)
        {
            _live.EnsureRegion(Start.Region);
            foreach ((int x, int z) in blocked) _live.Or(x, z, 0, TileCollisionFlags.Blocked);
            _owner = TileVersionReads.Create(out ulong writer);
            _context = TileMapParityTests.Context(TileMapParityTests.Send(writer, TileMapParityTests.Capture(_live), [], default));
            _lease = TileVersionReads.Lease(writer, out _);
        }

        /// <summary>Searches with the live search as the control.</summary>
        internal (khaoz_tiles_path_result Result, TileCoord[] Steps) Search(LentScratch scratch, Query query)
        {
            var found = _lease.Borrow(token => (Steps: scratch.Search(token, _context, query, out var answer), answer.Result));
            Assert.Equal(query.Live(_live, new TilePathfinderScratch(), out int goalIndex).Tiles, found.Steps);
            Assert.Equal(goalIndex, query.Ordered ? found.Result.goal_index : -1);
            return (found.Result, found.Steps);
        }

        internal Answer Find(LentScratch scratch, Query query, bool goalsInQueue = false) =>
            _lease.Borrow(token => scratch.Find(token, _context, query, goalsInQueue));

        public void Dispose()
        {
            _lease.Dispose();
            _owner.Dispose();
        }
    }

    [NativeFact]
    public void ReusedWorkspaceRejectsTheOldPath()
    {
        using var north = new MirroredMap((22, 19), (22, 20));
        using var south = new MirroredMap((22, 20), (22, 21));
        LentScratch scratch = new(), other = new();
        var older = north.Search(scratch, Walk);
        var newer = north.Search(scratch, Walk);
        var foreign = south.Search(other, Walk);

        // Only the id tells the three results apart, although the other workspace holds another walk.
        Assert.NotEqual(newer.Steps, foreign.Steps);
        foreach (var path in (khaoz_tiles_path_record[])[older.Result.path, foreign.Result.path])
        {
            Assert.NotEqual(newer.Result.path.search, path.search);
            Assert.Equal(newer.Result.path, path with { search = newer.Result.path.search });
        }
        AssertUnread(KHAOZ_ERROR_STALE_HANDLE, scratch, older.Result);
        AssertUnread(KHAOZ_ERROR_STALE_HANDLE, scratch, foreign.Result);
        AssertUnread(KHAOZ_ERROR_STALE_HANDLE, other, newer.Result);
        AssertRead(scratch, newer);
        AssertRead(other, foreign);

        // A search that opens no window still ends the last one.
        var home = north.Search(scratch, Walk with { Ordered = false, Goals = [Start] });
        AssertUnread(KHAOZ_ERROR_STALE_HANDLE, scratch, newer.Result);
        AssertRead(scratch, home);
        AssertRead(new LentScratch { Active = scratch.Active }, home);
    }

    [NativeFact]
    public void ShortSharedOrDamagedStorageLeavesTheEarlierPathReadable()
    {
        using var map = new MirroredMap();
        var scratch = new LentScratch();
        var held = map.Search(scratch, Walk);
        var (active, used) = (scratch.Active, scratch.Used);
        Assert.Equal(new khaoz_tiles_path_requirements { distances = 81, parents = 81, queue = 81, goal_cells = 2 }, used);
        int[] distances = scratch.Distances, queue = scratch.Queue, goalCells = scratch.GoalCells;
        byte[] parents = scratch.Parents;

        AssertRefused(KHAOZ_ERROR_INSUFFICIENT_CAPACITY, used, () => scratch.Distances = distances[..^1]);
        AssertRefused(KHAOZ_ERROR_INSUFFICIENT_CAPACITY, used, () => scratch.Parents = parents[..^1]);
        AssertRefused(KHAOZ_ERROR_INSUFFICIENT_CAPACITY, used, () => scratch.Queue = queue[..^1]);
        AssertRefused(KHAOZ_ERROR_INSUFFICIENT_CAPACITY, used, () => scratch.GoalCells = goalCells[..^1]);
        AssertRefused(KHAOZ_ERROR_INVALID_ARGUMENT, default, () => { }, goalsInQueue: true);

        var steps = new khaoz_tiles_tile_coord[held.Steps.Length - 1];
        Array.Fill(steps, Canary);
        Assert.Equal((int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY, scratch.Read(held.Result, steps, out var counts));
        Assert.Equal((0u, (uint)held.Steps.Length), (counts.steps_written, counts.steps_required));
        Assert.All(steps, step => Assert.Equal(Canary, step));

        var tampered = held.Result;
        tampered.path.side = 7;
        AssertUnread(KHAOZ_ERROR_INVALID_ARGUMENT, scratch, tampered);
        // The cell one step short of the goal, whose parent is no direction, or whose parent is the goal.
        const int before = 4 * 9 + 4 + 2;
        byte parent = parents[before];
        foreach (byte wrong in (byte[])[(byte)TileDirections.All.Count, (byte)TileDirection.W])
        {
            parents[before] = wrong;
            AssertUnread(KHAOZ_ERROR_INVALID_ARGUMENT, scratch, held.Result);
        }
        parents[before] = parent;
        AssertRead(scratch, held);

        void AssertRefused(khaoz_status_code status, khaoz_tiles_path_requirements required, Action change, bool goalsInQueue = false)
        {
            change();
            var (lentDistances, lentParents) = (scratch.Distances.ToArray(), scratch.Parents.ToArray());
            var (lentQueue, lentCells) = (scratch.Queue.ToArray(), scratch.GoalCells.ToArray());
            var answer = map.Find(scratch, Walk, goalsInQueue);
            Assert.Equal(((int)status, required), (answer.Status, answer.Required));
            Assert.Equal((default(khaoz_tiles_path_record), 0L, 0u), (answer.Result.path, answer.Result.expanded_cells, answer.Result.searches));
            Assert.Equal((default(khaoz_tiles_product_outcome), default(khaoz_tiles_refusal)), (answer.Outcome, answer.Refusal));
            Assert.Equal((active, used), (scratch.Active, scratch.Used));
            Assert.Equal(lentDistances, scratch.Distances);
            Assert.Equal(lentParents, scratch.Parents);
            Assert.Equal(lentQueue, scratch.Queue);
            Assert.Equal(lentCells, scratch.GoalCells);
            (scratch.Distances, scratch.Parents, scratch.Queue, scratch.GoalCells) = (distances, parents, queue, goalCells);
            AssertRead(scratch, held);
        }
    }

    internal static void AssertRead(LentScratch scratch, (khaoz_tiles_path_result Result, TileCoord[] Steps) held)
    {
        var steps = new khaoz_tiles_tile_coord[held.Steps.Length];
        Assert.Equal((int)KHAOZ_OK, scratch.Read(held.Result, steps, out var counts));
        Assert.Equal((uint)steps.Length, counts.steps_written);
        Assert.Equal(held.Steps, steps.Select(step => new TileCoord(step.x, step.z, step.plane)));
    }

    internal static void AssertUnread(khaoz_status_code status, LentScratch scratch, khaoz_tiles_path_result result)
    {
        var steps = new khaoz_tiles_tile_coord[8];
        Array.Fill(steps, Canary);
        Assert.Equal((int)status, scratch.Read(result, steps, out var counts));
        Assert.Equal(default, counts);
        Assert.All(steps, step => Assert.Equal(Canary, step));
    }
}
