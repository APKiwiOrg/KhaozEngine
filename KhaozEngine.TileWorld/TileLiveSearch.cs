using System;
using System.Collections.Generic;
using System.IO;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Native.Interop.khaoz_tiles_path_mode;

namespace KhaozEngine.TileWorld;

/// <summary>Runs the searches of TilePathfinder on the live map, in the buffers of a scratch.</summary>
internal static unsafe class TileLiveSearch
{
    internal static TilePath ToGoal(TileCollisionMap map, int plane, TileCoord start, TileCoord goal, int agentSize,
        int radius, TilePathfinderScratch? scratch)
    {
        var held = scratch ?? TilePathfinderScratch.OneOff();
        held.Live.ReserveTargets(1);
        held.Live.Targets[0] = TileMapRead.Coord(goal);
        return Search(map, plane, start, 1, KHAOZ_TILES_PATH_SINGLE, agentSize, radius, held, out _);
    }

    internal static TilePath ToAny(TileCollisionMap map, int plane, TileCoord start, IReadOnlyList<TileCoord> goals,
        int agentSize, int radius, TilePathfinderScratch? scratch, out int goalIndex)
    {
        var held = scratch ?? TilePathfinderScratch.OneOff();
        int count = goals.Count;
        held.Live.ReserveTargets(count);
        for (int i = 0; i < count; i++) held.Live.Targets[i] = TileMapRead.Coord(goals[i]);
        return Search(map, plane, start, count, KHAOZ_TILES_PATH_ORDERED, agentSize, radius, held, out goalIndex);
    }

    private static TilePath Search(TileCollisionMap map, int plane, TileCoord start, int count, khaoz_tiles_path_mode mode,
        int agentSize, int radius, TilePathfinderScratch held, out int goalIndex)
    {
        var question = new khaoz_tiles_path_question
        {
            start = TileMapRead.Coord(start), plane = plane, goal_count = (uint)count, agent_size = agentSize,
            radius = radius, mode = (byte)mode,
        };
        var live = held.Live;
        khaoz_tiles_path_answer answer;
        while (true)
        {
            int status = live.FindPaths(map, new ReadOnlySpan<khaoz_tiles_path_question>(&question, 1),
                live.Targets.AsSpan(0, count), new Span<khaoz_tiles_path_answer>(&answer, 1), live.Steps, out var needs);
            // A search with a window rewrites the arrays that an older walk is read from.
            if (needs.cells != 0) held.Native?.Active = default;
            if (status == (int)KHAOZ_OK) break;
            if (status != (int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY) TileNativeRefusal.ThrowIfFailed(status, default);
            if (!live.Grow(needs.cells, needs.goals, needs.steps)) throw new InvalidDataException();
        }

        TileProductOutcome.ThrowIfFailed((int)KHAOZ_OK, answer.outcome, default);
        held.CellsExpanded += answer.expanded_cells;
        held.SearchesRun += (int)answer.searches;
        goalIndex = answer.goal_index;
        return new(Tiles(live.Steps.AsSpan((int)answer.first_step, (int)answer.step_count)), answer.reached != 0,
            new(start.X, start.Z, plane));
    }

    internal static TileCoord[] Tiles(ReadOnlySpan<khaoz_tiles_tile_coord> rows)
    {
        if (rows.IsEmpty) return [];
        var tiles = new TileCoord[rows.Length];
        for (int i = 0; i < tiles.Length; i++) tiles[i] = new(rows[i].x, rows[i].z, rows[i].plane);
        return tiles;
    }
}
