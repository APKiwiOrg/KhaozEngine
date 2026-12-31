using System.Collections.Immutable;

namespace KhaozEngine.TileWorld;

/// <summary>The source's file and marker indexes and the staging state kept by a step.</summary>
internal readonly record struct TileSourceIndex(TileSourceTable<RegionCoord, string> Known, TileSourceTable<string, TileMarker> Markers,
    ImmutableDictionary<RegionCoord, ImmutableHashSet<string>> MarkersByRegion, bool UsedStagedRegion);
