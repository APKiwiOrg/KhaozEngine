using System.Collections.Generic;

namespace KhaozEngine.TileWorld;

/// <summary>A rebake beside the map of an editing document. The map stays as it is until <see cref="Install"/>.</summary>
internal sealed class TileCollisionDraft(TileCollisionMap map, IReadOnlyList<(TileRect Rect, int Plane)> dirty)
{
    readonly TileCollisionMap _copy = new(map);
    TileCollisionBatch? _batch;

    internal void Rebake(TileWorldDocument document, TileWorldCatalogs catalogs)
    {
        int count = dirty.Count;
        if (count == 1)
        {
            var (rect, plane) = dirty[0];
            TileCollisionBaker.Rebake(_copy, document, catalogs, rect, plane);
            return;
        }
        if (count > 1 && new TileCollisionRebake(_copy, document, catalogs).TryRebake(dirty)) return;
        foreach (var (rect, plane) in dirty)
            TileCollisionBaker.Rebake(_copy, document, catalogs, rect, plane);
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
