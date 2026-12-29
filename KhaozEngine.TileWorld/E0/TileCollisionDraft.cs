using System.Collections.Generic;

namespace KhaozEngine.TileWorld;

/// <summary>A rebake beside the map of an editing document. The map stays as it is until <see cref="Install"/>.</summary>
internal sealed class TileCollisionDraft
{
    /// <summary>Copies the storage that the areas and their edge of one tile reach.</summary>
    internal TileCollisionDraft(TileCollisionMap map, IReadOnlyList<(TileRect Rect, int Plane)> dirty) => throw null!;

    internal void Rebake(TileWorldDocument document, TileWorldCatalogs catalogs) => throw null!;

    /// <summary>Takes the room that the map and its mirror need. The map takes no other write before <see cref="Install"/>.</summary>
    internal void Reserve() => throw null!;

    /// <summary>Cannot fail.</summary>
    internal void Install() => throw null!;
}

internal static class TileCollisionMapHold
{
    /// <summary>While the history holds a map, every public write to it is refused with <see cref="TileWorldRefusalAdded.StepRunning"/>.</summary>
    internal static void Hold(TileCollisionMap map, bool held) => throw null!;
}
