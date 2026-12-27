using System;
using System.Collections.Generic;

namespace KhaozEngine.TileWorld;

/// <summary>The document time captured for one native version.</summary>
internal sealed class TileVersion(ulong at)
{
    internal ulong At { get; } = at;
}

/// <summary>A loaded region, its cause and the blocks captured for it.</summary>
internal readonly record struct TileHandedRegion(TileRegion Region, bool Arrived, bool Edited)
{
    internal TileNativeBlock? Objects { get; init; }
    internal TileNativeBlock? Markers { get; init; }

    /// <summary>Six block slots per plane in native layer order, with null for an absent layer.</summary>
    internal ReadOnlyMemory<TileNativeBlock?> Layers { get; init; }
}

/// <summary>The changes for one native handover, with ownership of every captured block.</summary>
internal sealed class TileHandover
{
    internal TileVersion? Base { get; init; }
    internal ulong At { get; init; }
    internal IReadOnlyList<TileHandedRegion> Loaded { get; init; } = [];
    internal required IReadOnlyDictionary<RegionCoord, TileDeparture> Departed { get; init; }
    internal int Parts { get; init; }

    internal enum Storage { Loaded, Layers, Departed, Result }

    [ThreadStatic]
    internal static Action<Storage>? BeforeAllocationForTests;
}
