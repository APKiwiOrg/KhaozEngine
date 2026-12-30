using System;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.TileWorld;

/// <summary>One caller's reusable workspace for native path batches.</summary>
internal sealed unsafe class TileLivePathScratch(bool borrows = false)
{
    // The queue and the steps hold nothing between calls, so a search without a scratch borrows those of its thread.
    const int SpareSide = 2 * TilePathfinder.DefaultMaxRadius + 1;
    const int SpareCells = SpareSide * SpareSide, SpareSteps = 8 * SpareSide;
    [ThreadStatic] static int[]? t_queue;
    [ThreadStatic] static khaoz_tiles_tile_coord[]? t_steps;

    int[] _distances = [], _queue = [], _goals = [];
    byte[] _parents = [];
    uint _cleanCells;

    internal int[] Distances => _distances;
    internal byte[] Parents => _parents;
    /// <summary>The goal tiles and the steps of one search, kept so that a tick allocates neither.</summary>
    internal khaoz_tiles_tile_coord[] Targets { get; private set; } = [];
    internal khaoz_tiles_tile_coord[] Steps { get; private set; } = [];

    internal void Reserve(int cells, int goals)
    {
        if (_goals.Length < goals) _goals = new int[goals];
        if (_distances.Length >= cells) return;
        var distances = new int[cells];
        var parents = new byte[cells];
        bool spare = borrows && cells <= SpareCells;
        var queue = spare ? t_queue ??= new int[SpareCells] : new int[cells];
        // Few walks are longer than eight sides of their window, so a search rarely has to run a second time.
        int steps = Math.Min(cells, Math.Max(256, 8 * (int)Math.Sqrt(cells)));
        if (spare && Steps.Length == 0) Steps = t_steps ??= new khaoz_tiles_tile_coord[SpareSteps];
        ReserveSteps(steps);
        _distances = distances;
        _parents = parents;
        _queue = queue;
        _cleanCells = 0;
    }

    internal void ReserveTargets(int count)
    {
        if (Targets.Length < count) Targets = new khaoz_tiles_tile_coord[count];
    }

    internal void ReserveSteps(int count)
    {
        if (Steps.Length < count) Steps = new khaoz_tiles_tile_coord[count];
    }

    /// <summary>Makes the room that a short call asked for. False when it already had all of it.</summary>
    internal bool Grow(uint cells, uint goals, uint steps)
    {
        bool grows = cells > (uint)_distances.Length || goals > (uint)_goals.Length || steps > (uint)Steps.Length;
        Reserve(checked((int)cells), checked((int)goals));
        ReserveSteps(checked((int)steps));
        return grows;
    }

    /// <summary>Another search wrote the distances, so none of them counts as clean.</summary>
    internal void Dirty() => _cleanCells = 0;

    internal int FindPaths(TileCollisionMap map, ReadOnlySpan<khaoz_tiles_path_question> questions,
        ReadOnlySpan<khaoz_tiles_tile_coord> goals, Span<khaoz_tiles_path_answer> answers,
        Span<khaoz_tiles_tile_coord> steps, out khaoz_tiles_path_needs needs)
    {
        if (answers.Length < questions.Length) throw new ArgumentException("Too few path answers.", nameof(answers));
        fixed (khaoz_tiles_path_question* input = questions)
        fixed (khaoz_tiles_tile_coord* requested = goals, written = steps)
        fixed (khaoz_tiles_path_answer* output = answers)
        fixed (int* distances = _distances, queue = _queue, goalCells = _goals)
        fixed (byte* parents = _parents)
        {
            var batch = new khaoz_tiles_path_batch
            {
                byte_size = (uint)sizeof(khaoz_tiles_path_batch),
                abi_version = KHAOZ_NATIVE_ABI_VERSION,
                questions = input,
                goals = requested,
                answers = output,
                steps = written,
                question_count = (uint)questions.Length,
                goal_count = (uint)goals.Length,
                step_capacity = (uint)steps.Length,
                scratch = new()
                {
                    distances = distances, queue = queue, goal_cells = goalCells, parents = parents,
                    cell_capacity = (uint)_distances.Length, goal_capacity = (uint)_goals.Length, clean_cells = _cleanCells,
                },
            };
            khaoz_tiles_path_needs required = default;
            int status = map.Live.FindPaths(&batch, &required);
            _cleanCells = batch.scratch.clean_cells;
            needs = required;
            return status;
        }
    }

    /// <summary>One reach question in these buffers. The tile buffer of the goals takes the anchors.</summary>
    internal int FindReach(TileCollisionMap map, khaoz_tiles_reach_call call, khaoz_tiles_reach_answer* answer,
        khaoz_tiles_path_needs* needs)
    {
        fixed (khaoz_tiles_tile_coord* anchors = Targets, written = Steps)
        fixed (int* distances = _distances, queue = _queue, goalCells = _goals)
        fixed (byte* parents = _parents)
        {
            call.anchors = anchors;
            call.anchor_capacity = (uint)Targets.Length;
            call.steps = written;
            call.step_capacity = (uint)Steps.Length;
            call.scratch = new()
            {
                distances = distances, queue = queue, goal_cells = goalCells, parents = parents,
                cell_capacity = (uint)_distances.Length, goal_capacity = (uint)_goals.Length, clean_cells = _cleanCells,
            };
            int status = map.Live.FindReach(&call, answer, needs);
            _cleanCells = call.scratch.clean_cells;
            return status;
        }
    }
}
