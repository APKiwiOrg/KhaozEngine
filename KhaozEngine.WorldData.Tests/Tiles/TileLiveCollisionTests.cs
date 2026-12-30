using System;
using System.Runtime.CompilerServices;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Native.Interop.khaoz_tiles_move_kind;
using static KhaozEngine.Native.Interop.khaoz_tiles_path_mode;

namespace KhaozEngine.Tests.WorldData;

[Collection("AllocSensitive")]
public sealed class TileLiveCollisionTests
{
    [NativeFact]
    public void The_region_block_outlives_removal_and_collection_of_the_managed_map()
    {
        var (map, owner, block) = Detach();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(map.IsAlive);
        Assert.False(owner.IsAlive);
        Assert.Equal((ushort)TileCollisionFlags.WallE, TileCollisionFlagsView.Read(block, TileRegion.TileCount));

        [MethodImpl(MethodImplOptions.NoInlining)]
        static (WeakReference, WeakReference, TileNativeBlock) Detach()
        {
            var map = new TileCollisionMap(2);
            map.EnsureRegion(default);
            map.Or(0, 0, 1, TileCollisionFlags.WallE);
            var block = map.Block(default)!;
            map.RemoveRegion(default);
            Assert.Equal(TileCollisionFlags.Blocked, map.Get(0, 0, 1));
            Assert.Equal((ushort)TileCollisionFlags.WallE, TileCollisionFlagsView.Read(block, TileRegion.TileCount));
            return (new(map), new(map.Live), block);
        }
    }

    [NativeFact]
    public void A_map_returned_by_a_finalizer_keeps_its_native_share_until_it_dies()
    {
        var baseline = TileLayerTests.Settle();
        UseReturnedMap();
        Assert.Equal(baseline, TileLayerTests.Settle());

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void UseReturnedMap()
        {
            var returned = new ReturnedMap();
            LeaveMapForFinalization(returned);
            TileLayerTests.Settle();
            var map = Assert.IsType<TileCollisionMap>(returned.Map);

            // Exercise the token before the borrowed address so a stale owner fails without reading freed memory.
            map.EnsureRegion(new(1, 0));
            var start = new TileCoord(63, 4, 0);
            var goal = new TileCoord(64, 4, 0);
            Assert.True(map.Live.CanMove(start, 1, (byte)KHAOZ_TILES_MOVE_STEP, TileDirection.E));

            var scratch = new TileLivePathScratch();
            scratch.Reserve(9, 0);
            var question = new khaoz_tiles_path_question
            {
                start = TileMapRead.Coord(start), agent_size = 1, radius = 1, goal_count = 1,
                mode = (byte)KHAOZ_TILES_PATH_SINGLE,
            };
            Span<khaoz_tiles_path_answer> answers = stackalloc khaoz_tiles_path_answer[1];
            Span<khaoz_tiles_tile_coord> steps = stackalloc khaoz_tiles_tile_coord[1];
            Assert.Equal((int)KHAOZ_OK, scratch.FindPaths(map, [question], [TileMapRead.Coord(goal)], answers, steps, out _));
            Assert.Equal(((byte)1, 1U), (answers[0].reached, answers[0].step_count));
            Assert.Equal(goal, new TileCoord(steps[0].x, steps[0].z, steps[0].plane));
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void LeaveMapForFinalization(ReturnedMap result)
    {
        var map = new TileCollisionMap(1);
        map.EnsureRegion(default);
        _ = new ReturnMap(map, result);
    }

    private sealed class ReturnedMap
    {
        internal TileCollisionMap? Map;
    }

    private sealed class ReturnMap(TileCollisionMap map, ReturnedMap result)
    {
        ~ReturnMap() => result.Map = map;
    }

    [NativeFact]
    public void Batched_paths_match_managed_steps_ties_and_expansion_counts()
    {
        var random = new Random(45071);
        var expected = new TilePathfinderScratch();
        var actual = new TileLivePathScratch();
        actual.Reserve(41 * 41, 3);
        var steps = new khaoz_tiles_tile_coord[2 * 41 * 41];
        for (int fixture = 0; fixture < 16; fixture++)
        {
            var collision = new TileCollisionMap(2);
            int baseX = fixture % 4 == 0 ? 0 : -64, baseZ = fixture % 3 == 0 ? -64 : 0;
            for (int rz = -1; rz <= 1; rz++)
                for (int rx = -1; rx <= 1; rx++)
                {
                    if ((rx != 0 || rz != 0) && random.Next(3) == 0) continue;
                    var region = new RegionCoord((baseX >> 6) + rx, (baseZ >> 6) + rz);
                    collision.EnsureRegion(region);
                    if (fixture % 4 == 0) continue;
                    for (int i = 0; i < 225; i++)
                        collision.Or(region.OriginX + random.Next(64), region.OriginZ + random.Next(64), random.Next(2),
                            (TileCollisionFlags)(1 << random.Next(9)));
                }
            for (int size = 1; size <= 65; size++)
            {
                int edge = fixture % 2 == 0 ? 63 : 0;
                var start = new TileCoord(baseX + edge + random.Next(-2, 3), baseZ + edge + random.Next(-2, 3), 7);
                int plane = fixture % 7 == 0 ? -1 : fixture % 2;
                int radius = size <= 8 ? random.Next(1, 21) : 2;
                TileCoord Near(int dx, int dz) => new(start.X + dx, start.Z + dz, 9);
                TileCoord[] goals = (fixture % 6) switch
                {
                    0 => [Near(1, 0), Near(-1, 0), Near(1, 0)],
                    1 => [Near(0, 0), Near(1, 1)],
                    2 => [new(int.MaxValue, int.MinValue, 0), Near(radius, radius)],
                    3 => [],
                    _ => [Near(2, 1), Near(2, 2), Near(-2, -2)]
                };
                Verify(collision, plane, start, fixture % 5 == 0 ? start : Near(radius, size % 5), goals, size, radius);
            }

            var crossing = new TileCoord(baseX + 63, baseZ + 63, 0);
            collision.RemoveRegion(RegionCoord.Of(crossing.X + 1, crossing.Z));
            Verify(collision, 0, crossing, crossing with { X = crossing.X + 4 }, [crossing], 1, 12);
            collision.EnsureRegion(RegionCoord.Of(crossing.X + 1, crossing.Z));
            Verify(collision, 0, crossing, crossing with { X = crossing.X + 4 }, [crossing], 1, 12);
        }
        var endpointMap = new TileCollisionMap(2);
        foreach (int coordinate in new[] { int.MinValue + 2, int.MaxValue - 3 })
        {
            var start = new TileCoord(coordinate, coordinate, 0);
            endpointMap.EnsureRegion(RegionCoord.Of(coordinate, coordinate));
            Verify(endpointMap, 0, start, new(int.MaxValue, int.MinValue, 0), [start], 2, 2);
        }
        var sparse = new TileCollisionMap(2);
        foreach (int size in new[] { 96, 128, 129, int.MaxValue })
            Verify(sparse, 0, new(-1, -1, 0), new(1, 1, 0), [new(1, 1, 0)], size, 2);

        var open = new TileCollisionMap(1);
        for (int rz = -1; rz <= 2; rz++)
            for (int rx = -1; rx <= 2; rx++)
                open.EnsureRegion(new(rx, rz));
        Verify(open, 0, new(-1, -1, 2), new(0, 0, 3), [new(1, 0, 7), new(0, 0, 8)], 129, 2);

        open.Or(1, 0, 0, TileCollisionFlags.Blocked);
        open.Or(2, 0, 0, TileCollisionFlags.Blocked);
        Verify(open, 0, new(0, 0, 0), new(2, 0, 0), [new(2, 0, 0)], 1, 20);
        Verify(open, 0, new(0, 0, 0), new(-1, 0, 0), [new(-1, 0, 0)], 1, 20);

        void Verify(TileCollisionMap map, int plane, TileCoord start, TileCoord goal, TileCoord[] goals, int size, int radius)
        {
            var targets = new khaoz_tiles_tile_coord[goals.Length + 1];
            targets[0] = TileMapRead.Coord(goal);
            for (int i = 0; i < goals.Length; i++) targets[i + 1] = TileMapRead.Coord(goals[i]);
            var single = new khaoz_tiles_path_question
            {
                start = TileMapRead.Coord(start), plane = plane, first_goal = 0, goal_count = 1,
                agent_size = size, radius = radius, mode = (byte)KHAOZ_TILES_PATH_SINGLE,
            };
            var ordered = single with
            {
                first_goal = 1, goal_count = (uint)goals.Length, mode = (byte)KHAOZ_TILES_PATH_ORDERED,
            };
            Span<khaoz_tiles_path_answer> answers = stackalloc khaoz_tiles_path_answer[2];
            Assert.Equal((int)KHAOZ_OK, actual.FindPaths(map, [single, ordered], targets, answers, steps, out var needs));

            long beforeCells = expected.CellsExpanded;
            int beforeSearches = expected.SearchesRun;
            TilePath path = TilePathfinder.ManagedFindPath(map, plane, start, goal, size, radius, expected);
            Compare(path, path.Reached ? 0 : -1, answers[0], beforeCells, beforeSearches);
            beforeCells = expected.CellsExpanded;
            beforeSearches = expected.SearchesRun;
            path = TilePathfinder.ManagedFindPathToAny(map, plane, start, goals, size, radius, expected, out int winner);
            Compare(path, winner, answers[1], beforeCells, beforeSearches);
            Assert.Equal(answers[0].step_count + answers[1].step_count, needs.steps);
        }

        void Compare(TilePath path, int winner, khaoz_tiles_path_answer answer, long beforeCells, int beforeSearches)
        {
            Assert.Equal((byte)0, answer.outcome.kind);
            Assert.Equal((path.Reached, winner), (answer.reached == 1, answer.goal_index));
            Assert.Equal(expected.CellsExpanded - beforeCells, answer.expanded_cells);
            Assert.Equal((uint)(expected.SearchesRun - beforeSearches), answer.searches);
            var actualSteps = steps.AsSpan((int)answer.first_step, (int)answer.step_count);
            Assert.Equal(path.Tiles.Count, actualSteps.Length);
            for (int i = 0; i < actualSteps.Length; i++)
                Assert.Equal(path.Tiles[i], new TileCoord(actualSteps[i].x, actualSteps[i].z, actualSteps[i].plane));
        }
    }
}
