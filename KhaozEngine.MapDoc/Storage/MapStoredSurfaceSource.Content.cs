using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Identity;

namespace KhaozEngine.MapDoc.Storage;

public sealed partial class MapStoredSurfaceSource
{
    /// <summary>The authored content digest over the tile files the pinned generation names, one tile at a time.
    /// Each file is read by its pinned name and its content is checked against the pinned tile hash before any
    /// entry is used. The content then passes the loaded document's rules, with its messages, before the tile
    /// structure rules and the digest. The manifest is never reread and no directory is listed. Prefab
    /// reservations seed the numeric check, and the shared identity registry sees the pinned surfaces, the index
    /// record IDs and every verified tile, as the loaded path sees the whole document.</summary>
    internal string IdentityContentDigest(MapAssetClosure assets)
    {
        if (_pinnedTiles.SchemeVersion != MapDocumentHash.SchemeVersion)
            throw new MapDocumentException(MapDocumentRefusal.DocumentHashSchemeUnsupported,
                $"Whole authored identity requires tile hash scheme {MapDocumentHash.SchemeVersion}, " +
                $"the pinned manifest uses {_pinnedTiles.SchemeVersion}.")
            { ActualVersion = _pinnedTiles.SchemeVersion, SupportedVersions = [MapDocumentHash.SchemeVersion], FieldPath = "schemeVersion" };
        MapDocRegistry registry = MapDocRegistry.CreateDefault();
        var digest = new MapAuthoredContentDigest();
        var numericIds = new HashSet<long>(MapNativeValidation.PrefabNumericIds(_globals).Select(p => p.Id));
        var identities = new MapPrefabIdentityRegistry(_globals);
        identities.AddSurfaces(Surfaces.Select(s => s.Id));
        foreach (MapSurfaceIndexEntry indexed in EnumeratePinnedEntries(null)) identities.AddRecords(indexed.Key, indexed.RecordIds);
        foreach (MapTileEntry entry in _pinnedTiles.Entries)
        {
            MapTileContent content = PinnedTile(entry, registry);
            MapBoundDocumentValidation.ValidateContent(_globals, _surfaceLookup, content, numericIds, assets);
            identities.AddPlacements(content.Placements);
            try
            {
                MapTileValidator.Validate(content, "pinned tile", MapTileFile.FileName(entry.Coord, entry.Hash),
                    _pinnedTiles.TileSize, _sculptCellSize);
            }
            catch (MapDocumentException ex) { throw PinnedTileRefusal(MapPatchStatus.Corrupt, entry, ex); }
            // Duplicate IDs across tiles refuse here, so the content rules above leave them to the digest.
            MapDocumentFinding? duplicate = digest.AddFinding(content.Placements, content.Spawns, content.PlayerSpawns, content.SculptTiles);
            if (duplicate is not null)
                throw PinnedTileRefusal(MapPatchStatus.Corrupt, entry,
                    MapDocumentRefusalFactory.FromFinding(duplicate, duplicate.Message));
        }
        identities.Finish();
        return digest.Finish();
    }

    MapTileContent PinnedTile(MapTileEntry entry, MapDocRegistry registry)
    {
        // The hash names the file, so a value that is not a digest could name a path outside the shard.
        if (entry.Hash is not { Length: 64 } || entry.Hash.Any(c => c is not (>= '0' and <= '9' or >= 'a' and <= 'f')))
            throw PinnedTileRefusal(MapPatchStatus.Corrupt, entry, null);
        byte[] bytes;
        try { bytes = MapFileReader.Bytes(MapTileFile.PathOf(_directory, entry.Coord, entry.Hash), MapDocumentLimits.MaxTileBytes, PinnedTileBytes); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            throw PinnedTileRefusal(MapPatchStatus.Missing, entry, ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or MapDocumentException)
        {
            throw PinnedTileRefusal(MapPatchStatus.Corrupt, entry, ex);
        }
        try
        {
            using var reader = new StreamReader(new MemoryStream(bytes, writable: false), detectEncodingFromByteOrderMarks: true);
            MapTileContent content = MapTileFile.Parse(reader.ReadToEnd(), "pinned tile", entry.Coord, entry.Hash, registry);
            // A tile hash is canonical over the four lists, so the check runs on the parsed lists.
            string actualHash = MapDocumentHash.OfLists(content.Lists, registry);
            if (!string.Equals(actualHash, entry.Hash, StringComparison.Ordinal))
                throw new MapDocumentException(MapDocumentRefusal.DigestMismatch, "tile content does not match its pinned hash")
                { Tile = entry.Coord, ExpectedHash = entry.Hash, ActualHash = actualHash, DigestKind = "tile content" };
            return content;
        }
        catch (Exception ex) when (IsStorageFailure(ex))
        {
            throw PinnedTileRefusal(MapPatchStatus.Corrupt, entry, ex);
        }
    }

    static MapDocumentException PinnedTileBytes(long bytes) => new(MapDocumentRefusal.WorkCapacityExceeded, "tile storage byte limit")
    {
        FieldPath = "ByteCount",
        ActualByteCount = bytes,
        ActualInteger = bytes,
        MinimumInteger = 0,
        MaximumInteger = MapDocumentLimits.MaxTileBytes,
        Budget = nameof(MapDocumentLimits.MaxTileBytes),
        Limit = MapDocumentLimits.MaxTileBytes
    };

    static MapDocumentException PinnedTileRefusal(MapPatchStatus status, MapTileEntry entry, Exception? inner)
    {
        string message = string.Create(CultureInfo.InvariantCulture, $"{status} pinned tile ({entry.Coord.X}, {entry.Coord.Z}).");
        return inner is MapDocumentException refusal ? refusal.WithSourceName(null, message, tile: entry.Coord,
            patchStatus: status, expectedHash: entry.Hash)
            : new(MapDocumentRefusal.PinnedContentUnavailable, message, inner!)
            { PatchStatus = status, Tile = entry.Coord, ExpectedHash = entry.Hash, SubjectKind = "tile" };
    }
}
