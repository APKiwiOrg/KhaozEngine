namespace KhaozEngine.TileWorld.Editing;

/// <summary>Combines uninterrupted moves when replay can express both endpoints with one object row.</summary>
static class TileMoveFold
{
    internal static TileWorldChange? TryFold(TileWorldChange? first, TileWorldChange? last, long id)
    {
        if (first is null || last is null || !ReferenceEquals(first.Document, last.Document) ||
            MoveRow(first, id) is not { } origin || MoveRow(last, id) is not { } destination ||
            origin.RegionAfter != destination.RegionBefore || origin.IndexAfter != destination.IndexBefore ||
            !TileEditRows.Same(origin.After!, destination.Before!)) return null;

        // Replay keeps an object that stays in its region at its live slot.
        if (origin.RegionBefore == destination.RegionAfter && origin.IndexBefore != destination.IndexAfter) return null;

        return new()
        {
            Document = first.Document,
            Regions = [],
            RecordedAreas = [],
            Objects =
            [
                origin with
                {
                    After = destination.After, RegionAfter = destination.RegionAfter, IndexAfter = destination.IndexAfter,
                },
            ],
        };
    }

    static TileItemChange<TileObjectValues>? MoveRow(TileWorldChange change, long id) =>
        change is { Objects: [var row], Regions: [], ObjectGroups: [], Markers: [], MarkerGroups: [], Parts: null } &&
        row.Before?.Id == id && row.After?.Id == id ? row : null;
}
