using System;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.TileWorld;

/// <summary>One caller's reusable workspace for native path batches.</summary>
internal sealed unsafe class TileLivePathScratch
{
    int[] _distances = [], _queue = [], _goals = [];
    byte[] _parents = [];
    uint _cleanCells;

    internal void Reserve(int cells, int goals)
    {
        if (_goals.Length < goals) _goals = new int[goals];
        if (_distances.Length >= cells) return;
        var distances = new int[cells];
        var parents = new byte[cells];
        var queue = new int[cells];
        _distances = distances;
        _parents = parents;
        _queue = queue;
        _cleanCells = 0;
    }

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
}
