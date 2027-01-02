using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.MapDoc.Storage;

namespace KhaozEngine.MapEditor;

/// <summary>What the view of one editing session may read and prepare. A game keeps its own limits, these never reach it.</summary>
public sealed record MapEditSessionLimits
{
    // About twice what the dearest measured window needs. The README of this package has the numbers.

    /// <summary>The reads of one window.</summary>
    public MapQueryLimits Query { get; init; } = new(MaxPageReads: 224, MaxRecordReads: 128);

    /// <summary>The budgets of the view. The queue holds two windows, the one in work and the one that replaces it.</summary>
    public MapRenderBudgets Render { get; init; } = new(MaxPlanBytes: 192L << 20, MaxQueuedBytes: 384L << 20, MaxResidentCpuBytes: 512L << 20);

    /// <summary>The faces that one window may prepare.</summary>
    public int MaxPreparedFaces { get; init; } = 320_000;
}
