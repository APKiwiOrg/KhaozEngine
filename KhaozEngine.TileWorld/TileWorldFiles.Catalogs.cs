using System;
using System.Collections.Generic;
using System.IO;

namespace KhaozEngine.TileWorld;

public sealed partial class TileWorldFiles
{
    /// <summary>Resolves a saved world's catalog references to real paths within the content root, in manifest order.</summary>
    public static IReadOnlyList<string> ResolveCatalogs(string worldDirectory, string contentRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(worldDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(contentRoot);
        using var capture = TileManifestCapture.Read(worldDirectory, Path.GetFullPath(worldDirectory));
        return ResolveCatalogs(worldDirectory, contentRoot, capture.Open(null).Rows.Manifest.CatalogPaths);
    }

    internal static IReadOnlyList<string> ResolveCatalogs(string worldDirectory, string contentRoot,
        IReadOnlyList<string> references)
    {
        const int MaxReferences = 4096;
        if (references.Count > MaxReferences)
            throw new TileWorldException(TileWorldRefusal.WorldFileLimitExceeded, $"A world can resolve up to {MaxReferences} catalog references.")
            {
                SourceName = TileWorldFile.ManifestPath(worldDirectory),
                Field = "catalogPaths",
                Actual = references.Count,
                Limit = MaxReferences,
            };

        string root = Path.GetFullPath(contentRoot);
        string directory = Path.GetFullPath(worldDirectory);
        var resolved = new string[references.Count];
        for (int i = 0; i < resolved.Length; i++)
            resolved[i] = TileContentPath.Resolve(root, directory, references[i] ?? string.Empty);
        return Array.AsReadOnly(resolved);
    }
}
