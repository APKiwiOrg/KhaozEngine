using System;
using System.IO;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Native.Interop.khaoz_tiles_reach_kind;

namespace KhaozEngine.TileWorld;

/// <summary>The reach questions of KhaozEngine.TileWorld.Netcode, answered by C++ on the live map.</summary>
internal static unsafe class TileLiveReach
{
    private const int FewAnchors = 64;

    /// <summary>The tiles to act on a footprint from, in their order.</summary>
    internal static TileCoord[] Anchors(TileCollisionMap map, TileRect footprint, int plane, int agentSize, byte policy)
    {
        var question = Question(KHAOZ_TILES_REACH_ANCHORS, footprint, plane, agentSize, policy, default, 0);
        // Without room C++ would look for all of them only to count them, and then once more.
        khaoz_tiles_tile_coord* few = stackalloc khaoz_tiles_tile_coord[FewAnchors];
        var call = Call(question);
        call.anchors = few;
        call.anchor_capacity = FewAnchors;
        khaoz_tiles_reach_answer answer;
        khaoz_tiles_path_needs needs;
        int status = map.Live.FindReach(&call, &answer, &needs);
        if (status == (int)KHAOZ_OK)
        {
            Check(footprint, answer);
            return TileLiveSearch.Tiles(new(few, (int)answer.anchor_count));
        }
        if (status != (int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY) TileLiveCollisionMap.Check(status);

        TilePathfinderScratch? held = TilePathfinderScratch.OneOff();
        held.Live.ReserveTargets(checked((int)needs.goals));
        answer = Ask(map, footprint, question, ref held);
        return TileLiveSearch.Tiles(held!.Live.Targets.AsSpan(0, (int)answer.anchor_count));
    }

    /// <summary>Whether the tile is one of them. It builds no list.</summary>
    internal static bool Contains(TileCollisionMap map, TileRect footprint, int plane, TileCoord from, int agentSize, byte policy)
    {
        var call = Call(Question(KHAOZ_TILES_REACH_CONTAINS, footprint, plane, agentSize, policy, from, 0));
        khaoz_tiles_reach_answer answer;
        khaoz_tiles_path_needs needs;
        int status = map.Live.FindReach(&call, &answer, &needs);
        if (status != (int)KHAOZ_OK) TileLiveCollisionMap.Check(status);
        Check(footprint, answer);
        return answer.found != 0;
    }

    /// <summary>The nearest of them that a walk reaches, and the walk.</summary>
    internal static bool TryNearest(TileCollisionMap map, TileRect footprint, int plane, TileCoord from, int agentSize,
        int maxRadius, byte policy, TilePathfinderScratch? scratch, out TileCoord reachTile, out TilePath path)
    {
        reachTile = default;
        path = TilePath.Empty(from);
        var question = Question(KHAOZ_TILES_REACH_NEAREST, footprint, plane, agentSize, policy, from, maxRadius);
        var held = scratch;
        var answer = Ask(map, footprint, question, ref held);
        if (held is null) return false;
        held.CellsExpanded += answer.expanded_cells;
        held.SearchesRun += (int)answer.searches;
        if (answer.found == 0) return false;
        reachTile = new(answer.anchor.x, answer.anchor.z, answer.anchor.plane);
        path = new(TileLiveSearch.Tiles(held.Live.Steps.AsSpan(0, (int)answer.step_count)), reached: true,
            new(from.X, from.Z, plane));
        return true;
    }

    /// <summary>Asks in the buffers of the scratch, and again with more room when one of them was short.</summary>
    private static khaoz_tiles_reach_answer Ask(TileCollisionMap map, TileRect footprint, khaoz_tiles_reach_question question,
        ref TilePathfinderScratch? held)
    {
        while (true)
        {
            var call = Call(question);
            khaoz_tiles_reach_answer answer;
            khaoz_tiles_path_needs needs;
            int status = held is null
                ? map.Live.FindReach(&call, &answer, &needs)
                : held.Live.FindReach(map, call, &answer, &needs);
            // A search with a window rewrites the arrays that an older walk is read from.
            if (needs.cells != 0) held?.Native?.Active = default;
            if (status == (int)KHAOZ_OK)
            {
                Check(footprint, answer);
                return answer;
            }
            if (status != (int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY) TileLiveCollisionMap.Check(status);
            held ??= TilePathfinderScratch.OneOff();
            int anchors = held.Live.Targets.Length;
            held.Live.ReserveTargets(checked((int)needs.goals));
            if (!held.Live.Grow(needs.cells, needs.goals, needs.steps) && held.Live.Targets.Length == anchors)
                throw new InvalidDataException();
        }
    }

    private static khaoz_tiles_reach_call Call(khaoz_tiles_reach_question question) => new()
    {
        byte_size = (uint)sizeof(khaoz_tiles_reach_call), abi_version = KHAOZ_NATIVE_ABI_VERSION, question = question,
    };

    private static khaoz_tiles_reach_question Question(khaoz_tiles_reach_kind kind, TileRect footprint, int plane,
        int agentSize, byte policy, TileCoord from, int radius) => new()
    {
        from = TileMapRead.Coord(from), x = footprint.X, z = footprint.Z, width = footprint.Width, height = footprint.Height,
        plane = plane, agent_size = agentSize, radius = radius, kind = (byte)kind, policy = policy,
    };

    private static void Check(TileRect footprint, in khaoz_tiles_reach_answer answer)
    {
        TileProductOutcome.ThrowIfFailed((int)KHAOZ_OK, answer.outcome, default);
        if (answer.far_edge == 0) return;
        _ = footprint.Z1; // the refusal of TileRect for a far edge past an int
        _ = footprint.X1;
        throw new InvalidDataException();
    }
}
