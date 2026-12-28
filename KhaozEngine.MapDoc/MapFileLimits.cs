using System.Globalization;

namespace KhaozEngine.MapDoc;

/// <summary>The size limits of one read or write, and what a file beyond them is refused with.</summary>
internal sealed record MapFileLimits(long RootBytes, long ConvertedRootBytes, int RootContainers, long TileBytes, int TileRows)
{
    internal static readonly MapFileLimits Shipped = new(MapDocumentLimits.MaxRootBytes, MapDocumentLimits.MaxConvertedRootBytes,
        MapDocumentLimits.MaxRootContainers, MapDocumentLimits.MaxTileBytes, MapDocumentLimits.MaxTileRows);

    const string OlderVersion = "An engine version before 25.0.0 can load it and save it";

    internal MapDocumentException OneFileRead(long bytes, string? path) => new(MapDocumentRefusal.WorkCapacityExceeded,
        Text($"{path}: this map has {bytes} bytes and a one-file map can have {RootBytes}. {OlderVersion} as a directory of tiles."))
    { SourceName = path, Path = path, Budget = nameof(MapDocumentLimits.MaxRootBytes), ActualByteCount = bytes, Limit = RootBytes };

    internal MapDocumentException OneFileWrite(long bytes, string documentId) => new(MapDocumentRefusal.WorkCapacityExceeded,
        Text($"map '{documentId}' has {bytes} bytes as one file and a one-file map can have {RootBytes}. Nothing was written. Save it as a directory of tiles with MapDocumentFile.SaveTiled."))
    { DocumentId = documentId, Budget = nameof(MapDocumentLimits.MaxRootBytes), ActualByteCount = bytes, Limit = RootBytes };

    internal MapDocumentException ManifestRead(long bytes, string path) => new(MapDocumentRefusal.WorkCapacityExceeded,
        Text($"{path}: this manifest has {bytes} bytes and can have {RootBytes}. {OlderVersion} with a larger tile size."))
    { SourceName = path, Path = path, Budget = nameof(MapDocumentLimits.MaxRootBytes), ActualByteCount = bytes, Limit = RootBytes };

    internal MapDocumentException ManifestWrite(long bytes, string path) => new(MapDocumentRefusal.WorkCapacityExceeded,
        Text($"{path}: this manifest would have {bytes} bytes and can have {RootBytes}. Nothing was written. Use a larger tile size."))
    { Path = path, Budget = nameof(MapDocumentLimits.MaxRootBytes), ActualByteCount = bytes, Limit = RootBytes };

    internal MapDocumentException ConvertedRead(long bytes, int version, string where) => new(MapDocumentRefusal.WorkCapacityExceeded,
        Text($"{where}: this map has {bytes} bytes in formatVersion {version}, and a map of an older version can have {ConvertedRootBytes}. {OlderVersion} in formatVersion {MapDocumentFile.CurrentFormatVersion}."))
    { SourceName = where, Path = where, Budget = nameof(MapDocumentLimits.MaxConvertedRootBytes), ActualByteCount = bytes, Limit = ConvertedRootBytes, ActualVersion = version };

    internal MapDocumentException ContainersRead(long count, string where, bool manifest) => new(MapDocumentRefusal.WorkCapacityExceeded,
        Text($"{where}: this {(manifest ? "manifest" : "map")} has {count} objects and lists and can have {RootContainers}. {OlderVersion} {(manifest ? "with a larger tile size" : "as a directory of tiles")}."))
    { SourceName = where, Path = where, Budget = nameof(MapDocumentLimits.MaxRootContainers), ActualCount = count, Limit = RootContainers };

    internal MapDocumentException OneFileContainersWrite(long count, string documentId) => new(MapDocumentRefusal.WorkCapacityExceeded,
        Text($"map '{documentId}' has {count} objects and lists as one file and a one-file map can have {RootContainers}. Nothing was written. Save it as a directory of tiles with MapDocumentFile.SaveTiled."))
    { DocumentId = documentId, Budget = nameof(MapDocumentLimits.MaxRootContainers), ActualCount = count, Limit = RootContainers };

    internal MapDocumentException ManifestContainersWrite(long count, string path) => new(MapDocumentRefusal.WorkCapacityExceeded,
        Text($"{path}: this manifest would have {count} objects and lists and can have {RootContainers}. Nothing was written. Use a larger tile size."))
    { Path = path, Budget = nameof(MapDocumentLimits.MaxRootContainers), ActualCount = count, Limit = RootContainers };

    internal MapDocumentException TileRead(long bytes, string directory, MapTileCoord tile, string path) => new(MapDocumentRefusal.WorkCapacityExceeded,
        Text($"{directory}: tile ({tile.X}, {tile.Z}) has {bytes} bytes and a tile can have {TileBytes}. {OlderVersion} with a smaller tile size."))
    { SourceName = directory, Tile = tile, Path = path, Budget = nameof(MapDocumentLimits.MaxTileBytes), ActualByteCount = bytes, Limit = TileBytes };

    internal MapDocumentException TileWrite(long bytes, string directory, MapTileCoord tile) => new(MapDocumentRefusal.WorkCapacityExceeded,
        Text($"{directory}: tile ({tile.X}, {tile.Z}) would have {bytes} bytes and a tile can have {TileBytes}. Nothing was written. Use a smaller tile size."))
    { Path = directory, Tile = tile, Budget = nameof(MapDocumentLimits.MaxTileBytes), ActualByteCount = bytes, Limit = TileBytes };

    internal MapDocumentException RowsRead(long rows, string source, MapTileCoord tile, string path) => new(MapDocumentRefusal.WorkCapacityExceeded,
        Text($"{source}: tile ({tile.X}, {tile.Z}) has {rows} placements, spawns, player spawns and sculpt tiles and can have {TileRows}. {OlderVersion} with a smaller tile size."))
    { SourceName = source, Tile = tile, Path = path, Budget = nameof(MapDocumentLimits.MaxTileRows), ActualCount = rows, Limit = TileRows };

    internal MapDocumentException RowsWrite(long rows, string directory, MapTileCoord tile) => new(MapDocumentRefusal.WorkCapacityExceeded,
        Text($"{directory}: tile ({tile.X}, {tile.Z}) would have {rows} placements, spawns, player spawns and sculpt tiles and can have {TileRows}. Nothing was written. Use a smaller tile size."))
    { Path = directory, Tile = tile, Budget = nameof(MapDocumentLimits.MaxTileRows), ActualCount = rows, Limit = TileRows };

    static string Text(System.FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
