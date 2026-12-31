using System;
using System.IO;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Native.Interop.khaoz_tiles_path_mode;

namespace KhaozEngine.TileWorld;

/// <summary>What native searches keep in a <see cref="TilePathfinderScratch"/> besides the window arrays.</summary>
internal sealed class TilePathWorkspace
{
    internal int[] Queue = [], GoalCells = [];
    /// <summary>The native search whose walk the scratch still holds. Its id is zero when there is none.</summary>
    internal khaoz_tiles_path_record Active;
    internal khaoz_tiles_path_requirements Used;
    /// <summary>Runs after each search and before its walk is read, while the arrays are pinned for both.</summary>
    internal Action? BeforeReadForTests;
}

/// <summary>Runs one native search in the managed scratch of the caller.</summary>
internal static unsafe class TilePathAdapter
{
    /// <summary>The native answer to <see cref="TilePathfinder.FindPathToAny"/>, or to <see cref="TilePathfinder.FindPath"/> without <paramref name="multi"/>.</summary>
    internal static TilePath Search(in TileMapRead map, int plane, TileCoord start, ReadOnlySpan<TileCoord> goals, bool multi,
        int size, int radius, TilePathfinderScratch? scratch, out int goalIndex)
    {
        if (!multi && goals.Length != 1) throw new ArgumentException("A single search takes one goal.", nameof(goals));
        ulong lease = map.Borrow(out var context);
        TilePathfinder.RequireRadius(radius);
        TilePathfinder.RequireRepresentableWindow(start, radius);
        khaoz_tiles_tile_coord[] list = multi ? new khaoz_tiles_tile_coord[goals.Length] : [];
        for (int i = 0; i < list.Length; i++) list[i] = TileMapRead.Coord(goals[i]);
        var request = new khaoz_tiles_path_request
        {
            byte_size = (uint)sizeof(khaoz_tiles_path_request), abi_version = KHAOZ_NATIVE_ABI_VERSION,
            goal_count = (uint)list.Length, plane = plane, start = TileMapRead.Coord(start),
            goal = multi ? default : TileMapRead.Coord(goals[0]), agent_size = size, radius = radius,
            mode = (byte)(multi ? KHAOZ_TILES_PATH_ORDERED : KHAOZ_TILES_PATH_SINGLE),
        };

        scratch ??= new();
        var workspace = scratch.Native ??= new();
        if (TrySearch(lease, context, request, list, scratch, workspace, out var required, out goalIndex) is { } path) return path;
        // Only a search that passed every check asks for room, so a refused one never grows the scratch.
        Grow(scratch, workspace, required);
        return TrySearch(lease, context, request, list, scratch, workspace, out _, out goalIndex) ?? throw new InvalidDataException();
    }

    /// <summary>Searches and reads the walk under one set of pins. Null when the scratch is too short, with the counts it needs.</summary>
    private static TilePath? TrySearch(ulong lease, khaoz_tiles_read_context context, khaoz_tiles_path_request request,
        khaoz_tiles_tile_coord[] list, TilePathfinderScratch scratch, TilePathWorkspace workspace,
        out khaoz_tiles_path_requirements required, out int goalIndex)
    {
        fixed (khaoz_tiles_tile_coord* goals = list)
        fixed (int* distances = scratch.Dist, queue = workspace.Queue, goalCells = workspace.GoalCells)
        fixed (byte* parents = scratch.Parent)
        {
            request.goals = goals;
            var lent = new khaoz_tiles_path_workspace
            {
                byte_size = (uint)sizeof(khaoz_tiles_path_workspace), abi_version = KHAOZ_NATIVE_ABI_VERSION,
                distances = distances, distance_capacity = (uint)scratch.Dist.Length,
                parents = parents, parent_capacity = (uint)scratch.Parent.Length,
                queue = queue, queue_capacity = (uint)workspace.Queue.Length,
                goal_cells = goalCells, goal_cell_capacity = (uint)workspace.GoalCells.Length,
                active = workspace.Active, used = workspace.Used,
            };
            khaoz_tiles_path_requirements needed;
            khaoz_tiles_path_result found;
            khaoz_tiles_product_outcome outcome;
            khaoz_tiles_refusal refusal;
            int status = khaoz_tiles_find_path(lease, &context, &request, &lent, &needed, &found, &outcome, &refusal);
            (workspace.Active, workspace.Used) = (lent.active, lent.used);
            scratch.Live.Dirty();
            (required, goalIndex) = (needed, found.goal_index);
            if (status == (int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY) return null;
            TileProductOutcome.ThrowIfFailed(status, outcome, refusal);
            scratch.CellsExpanded += found.expanded_cells;
            scratch.SearchesRun += (int)found.searches;
            workspace.BeforeReadForTests?.Invoke();
            return new(ReadSteps(&lent, &found), found.reached != 0, new(request.start.x, request.start.z, request.plane));
        }
    }

    private static TileCoord[] ReadSteps(khaoz_tiles_path_workspace* lent, khaoz_tiles_path_result* found)
    {
        var steps = new khaoz_tiles_tile_coord[found->path.length];
        khaoz_tiles_path_counts counts;
        khaoz_tiles_refusal refusal;
        fixed (khaoz_tiles_tile_coord* rows = steps)
        {
            var buffers = new khaoz_tiles_path_buffers { steps = rows, step_capacity = (uint)steps.Length };
            int status = khaoz_tiles_read_path(lent, found, &buffers, &counts, &refusal);
            TileNativeRefusal.ThrowIfFailed(status, refusal);
        }
        if (counts.steps_written != steps.Length) throw new InvalidDataException();
        return Array.ConvertAll(steps, step => new TileCoord(step.x, step.z, step.plane));
    }

    /// <summary>Allocates everything before it replaces an array, so a failure leaves the scratch as it was.</summary>
    private static void Grow(TilePathfinderScratch scratch, TilePathWorkspace workspace, in khaoz_tiles_path_requirements required)
    {
        int[] queue = Fit(workspace.Queue, required.queue), goalCells = Fit(workspace.GoalCells, required.goal_cells);
        scratch.Reserve((int)required.distances);
        (workspace.Queue, workspace.GoalCells) = (queue, goalCells);

        static int[] Fit(int[] held, uint count) => held.Length >= count ? held : new int[count];
    }
}
