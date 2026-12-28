using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace KhaozEngine.TileWorld;

/// <summary>The durable result of a tile world save.</summary>
public enum TileWorldSaveOutcome
{
    Refused = 0,
    Saved = 1,
    SavedWithLeftovers = 2,
    Uncertain = 3,
}

/// <summary>Changes to the destination since the document last read or saved it.</summary>
public sealed class TileWorldDiskChange
{
    internal TileWorldDiskChange(IReadOnlyList<RegionCoord> added, IReadOnlyList<RegionCoord> removed,
        IReadOnlyList<RegionCoord> changed, bool otherManifestChanged, bool regionComparisonAvailable)
    {
        AddedRegions = Ordered(added);
        RemovedRegions = Ordered(removed);
        ChangedRegions = Ordered(changed);
        OtherManifestChanged = otherManifestChanged;
        RegionComparisonAvailable = regionComparisonAvailable;
    }

    /// <summary>Regions present only in the destination.</summary>
    public IReadOnlyList<RegionCoord> AddedRegions { get; }
    /// <summary>Regions no longer present in the destination.</summary>
    public IReadOnlyList<RegionCoord> RemovedRegions { get; }
    /// <summary>Regions with changed hashes or changed retained bytes.</summary>
    public IReadOnlyList<RegionCoord> ChangedRegions { get; }
    /// <summary>Whether manifest data outside the region list changed.</summary>
    public bool OtherManifestChanged { get; }
    /// <summary>Whether both manifests were available for region comparison.</summary>
    public bool RegionComparisonAvailable { get; }

    private static ImmutableArray<RegionCoord> Ordered(IEnumerable<RegionCoord> keys) =>
        [.. keys.Distinct().OrderBy(key => key.Rz).ThenBy(key => key.Rx)];
}
