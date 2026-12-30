using System;
using System.Collections.Generic;

namespace KhaozEngine.TileWorld;

/// <summary>A loaded region, its cause and the blocks captured for it.</summary>
internal readonly record struct TileHandedRegion(TileRegion Region, bool Arrived, bool Edited)
{
    internal TileNativeBlock? Objects { get; init; }
    internal TileNativeBlock? Markers { get; init; }

    /// <summary>Six block slots per plane in native layer order, with null for an absent layer.</summary>
    internal ReadOnlyMemory<TileNativeBlock?> Layers { get; init; }
}

/// <summary>The changes for one native handover, with a hold on every captured block.</summary>
internal sealed class TileHandover
{
    internal TileVersion? Base { get; init; }
    internal ulong At { get; init; }
    internal IReadOnlyList<TileHandedRegion> Loaded { get; init; } = [];
    internal required IReadOnlyDictionary<RegionCoord, TileDeparture> Departed { get; init; }
    internal int Parts { get; init; }

    /// <summary>Gives back the rows that were collected so far. Native code has shares of its own by then.</summary>
    internal void ReturnRows()
    {
        for (int i = 0; i < Loaded.Count; i++)
        {
            Loaded[i].Objects?.Return();
            Loaded[i].Markers?.Return();
        }
    }

    [ThreadStatic]
    private static bool _failNext;

    /// <summary>The next collection on this thread ends without memory after its last managed list.</summary>
    internal static void FailNextForTests(bool fail = true) => _failNext = fail;

    internal static void ThrowIfRefusedForTests()
    {
        if (!_failNext) return;
        _failNext = false;
        throw new OutOfMemoryException();
    }
}
