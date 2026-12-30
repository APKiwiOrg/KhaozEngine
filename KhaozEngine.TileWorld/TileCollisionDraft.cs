using System.Collections.Generic;

namespace KhaozEngine.TileWorld;

/// <summary>A rebake beside the map of an editing document. The map stays as it is until <see cref="Install"/>.</summary>
internal sealed class TileCollisionDraft(TileCollisionMap map, IReadOnlyList<(TileRect Rect, int Plane)> dirty)
{
    readonly TileCollisionMap _copy = new(map);
    TileCollisionBatch? _batch;

    internal void Rebake(TileWorldDocument document, TileWorldCatalogs catalogs)
    {
        // A union that stopped half way leaves no trace, because each area clears its own tiles again.
        if (TileCollisionUnion.TryRebake(_copy, document, catalogs, dirty)) return;
        foreach (var (rect, plane) in dirty) TileCollisionBaker.RebakeManaged(_copy, document, catalogs, rect, plane);
    }

    /// <summary>Takes the room that the map and its mirror need. The map takes no other write before <see cref="Install"/>.</summary>
    internal void Reserve()
    {
        _batch = _copy.DraftChanges();
        map.ReserveDraft(_batch);
    }

    /// <summary>Installs the reserved changes.</summary>
    internal void Install() => map.InstallReserved(_batch!.Changes);
}

internal static class TileCollisionMapHold
{
    /// <summary>While the history holds a map, every public write to it is refused with <see cref="TileWorldRefusal.StepRunning"/>.</summary>
    internal static void Hold(TileCollisionMap map, bool held) => map.Hold(held);
}
