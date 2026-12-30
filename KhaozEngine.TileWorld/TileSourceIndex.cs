using System.Collections.Generic;

namespace KhaozEngine.TileWorld;

/// <summary>What a source knows of its files. While a step runs the first change replaces the whole, so the step keeps the one from its start.</summary>
internal readonly record struct TileSourceIndex(Dictionary<RegionCoord, string> Known, Dictionary<string, TileMarker> Markers, bool UsedStagedRegion);

/// <summary>The same for the regions of a document that are not loaded, with the times of those that left.</summary>
internal readonly record struct TileKnownState(LinkedList<KeyValuePair<RegionCoord, TileDeparture>> Order,
    Dictionary<RegionCoord, LinkedListNode<KeyValuePair<RegionCoord, TileDeparture>>> Known,
    Dictionary<RegionCoord, ulong> Departed, Dictionary<RegionCoord, ulong> Edits, ulong ForgottenThrough);
