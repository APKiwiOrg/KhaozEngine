using System.Collections.Generic;

namespace KhaozEngine.TileWorld;

/// <summary>The region of each object id. It notes every write while a step runs.</summary>
internal sealed class TileObjectIndex
{
    internal TileRegion? Find(long id) => throw null!;
    internal void Reserve(int more) => throw null!;
    internal void Set(long id, TileRegion region) => throw null!;
    internal void Remove(long id) => throw null!;
    /// <summary>Builds the new index beside the old one and then changes them over.</summary>
    internal void Rebuild(TileRegionTable.Loop regions) => throw null!;

    /// <summary>The number of notes, which is the place to go back to.</summary>
    internal int BeginNotes() => throw null!;
    internal void GoBack(int place) => throw null!;
    internal void EndNotes() => throw null!;
    internal IEqualityComparer<long> Comparer => throw null!;
}
