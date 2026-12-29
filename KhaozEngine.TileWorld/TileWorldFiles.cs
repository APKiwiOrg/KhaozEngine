using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;

namespace KhaozEngine.TileWorld;

/// <summary>A region coordinate and its hash as listed in a saved world.</summary>
public readonly record struct TileWorldFileRegion(RegionCoord Region, string? Hash);

/// <summary>Counts promoted regions, removed staging files and leftover scratch files.</summary>
public readonly record struct TileWorldFinishSaveResult(int PromotedRegions, int RemovedFiles, int LeftoverScratchFiles);

/// <summary>A read-only view of a saved world manifest and the matching region files.</summary>
public sealed partial class TileWorldFiles
{
    /// <summary>Completes an interrupted save under the writer lock and verifies the resulting world files.</summary>
    public static TileWorldFinishSaveResult FinishSave(string directory) => FinishSaveWithLock(directory).Result;

    internal static (TileWorldFinishSaveResult Result, bool Exclusive) FinishSaveWithLock(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        using var save = TileSaveLock.Acquire(directory, create: false);
        return (save.Finish(verify: true), save.Exclusive);
    }

    private readonly string _directory;
    private readonly string _absoluteDirectory;
    private readonly Dictionary<RegionCoord, string?> _hashes;
    private volatile bool _usedStagedRegion;

    private TileWorldFiles(string directory, string absoluteDirectory, string manifestText, ImmutableArray<TileWorldFileRegion> regions)
    {
        _directory = directory;
        _absoluteDirectory = absoluteDirectory;
        ManifestText = manifestText;
        Regions = regions;
        _hashes = new(regions.Length);
        foreach (var row in regions) _hashes.Add(row.Region, row.Hash);
    }

    /// <summary>Captures and admits the manifest without opening any region files.</summary>
    public static TileWorldFiles Open(string directory, TileWorldLoadOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        string absoluteDirectory = Path.GetFullPath(directory);
        using var capture = TileManifestCapture.Read(directory, absoluteDirectory);
        var rows = capture.Open(options).Rows.Manifest.Regions;
        var regions = ImmutableArray.CreateBuilder<TileWorldFileRegion>(rows.Count);
        foreach (var row in rows) regions.Add(new(new(row.Rx, row.Rz), row.Hash));
        return new(directory, absoluteDirectory, capture.ReadOriginalText(), regions.MoveToImmutable());
    }

    /// <summary>The decoded original manifest text before any migration.</summary>
    public string ManifestText { get; }

    /// <summary>The keys and hashes in manifest order.</summary>
    public IReadOnlyList<TileWorldFileRegion> Regions { get; }

    /// <summary>True once a read on this view returned bytes from a staging file.</summary>
    public bool UsedStagedRegion => _usedStagedRegion;

    /// <summary>Returns owned bytes matching the captured hash or null for an unlisted region.</summary>
    public byte[]? ReadRegionFile(RegionCoord region)
    {
        if (!_hashes.TryGetValue(region, out string? expectedHash)) return null;
        var (bytes, usedStaged) = TileRegionDiskReader.ReadBytes(_directory, _absoluteDirectory, region, expectedHash);
        if (usedStaged) _usedStagedRegion = true;
        return bytes;
    }
}
