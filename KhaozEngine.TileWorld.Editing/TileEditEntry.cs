using System.Collections.Generic;

namespace KhaozEngine.TileWorld.Editing;

/// <summary>A committed undo position and the data that can move it in either direction.</summary>
sealed class TileEditEntry(TileEditRecord record, IReadOnlyList<TileDirtyRect> areas, object before, object after)
{
    internal TileEditRecord Record { get; set; } = record;
    internal IReadOnlyList<TileDirtyRect> Areas { get; set; } = areas;
    internal object Before { get; } = before;
    internal object After { get; } = after;
}
