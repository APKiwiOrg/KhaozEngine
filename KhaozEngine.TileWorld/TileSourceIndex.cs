using System.Collections.Generic;

namespace KhaozEngine.TileWorld;

/// <summary>What a source knows of its files. While a step runs the first change replaces the whole, so the step keeps the one from its start.</summary>
internal readonly record struct TileSourceIndex(Dictionary<RegionCoord, string> Known, Dictionary<string, TileMarker> Markers, bool UsedStagedRegion);
