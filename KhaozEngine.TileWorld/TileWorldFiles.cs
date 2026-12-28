using System;
using System.Collections.Generic;
using System.IO;

namespace KhaozEngine.TileWorld;

/// <summary>A region coordinate and its hash as listed in a saved world.</summary>
public readonly record struct TileWorldFileRegion(RegionCoord Region, string Hash);

/// <summary>A read-only view of a saved world manifest.</summary>
public sealed class TileWorldFiles
{
    private TileWorldFiles(string manifestText, IReadOnlyList<TileWorldFileRegion> regions)
    {
        ManifestText = manifestText;
        Regions = regions;
    }

    /// <summary>Captures and admits the manifest without opening any region files.</summary>
    public static TileWorldFiles Open(string directory, TileWorldLoadOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        using var capture = TileManifestCapture.Read(directory, Path.GetFullPath(directory));
        var rows = capture.Open(options).Rows.Manifest.Regions;
        var regions = new TileWorldFileRegion[rows.Count];
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            regions[i] = new(new(row.Rx, row.Rz), row.Hash);
        }
        return new(capture.ReadOriginalText(), Array.AsReadOnly(regions));
    }

    /// <summary>The decoded original manifest text before any migration.</summary>
    public string ManifestText { get; }

    /// <summary>The keys and hashes in manifest order.</summary>
    public IReadOnlyList<TileWorldFileRegion> Regions { get; }
}
