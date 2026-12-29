using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using KhaozEngine.Serialization;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc;

/// <summary>The tiled write ordering.
/// <para><b>The invariant:</b> at every instant the bytes on disk describe exactly one document, either the
/// complete previous version or the complete new one, never a mixture. The manifest names tiles by
/// coordinate, so if a tile's file name were fixed per coordinate the manifest could not tell old content
/// from new, and any window in which new bytes sit under an old manifest would violate the invariant by
/// construction. Therefore the file name encodes the version, and the canonical hash is already exactly that.
/// Two files with the same name have the same bytes, so a tile write is idempotent and a rename can never
/// destroy anything a manifest needs.</para>
/// <para>"Manifest last" alone is necessary and nowhere near sufficient, which is why every step below is
/// stated rather than implied.</para></summary>
internal static partial class MapTiledFile
{
    internal static void Save(MapDocument doc, string directory, MapDocRegistry registry, MapDocumentSaveOptions? save,
        MapSurfacePacking? packing = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        save ??= new MapDocumentSaveOptions();
        string root = Normalize(directory);

        // 1. Validate, then the four guards.
        IReadOnlyList<MapDocumentFinding> findings = MapDocumentValidator.ValidateFindings(doc, registry);
        if (findings.Count > 0)
            throw MapDocumentRefusalFactory.FromFinding(findings[0] with { SourceName = directory, Path = directory }, "refusing to save an invalid map document:\n  " + string.Join("\n  ", findings.Select(f => f.Message)), findings: findings);

        if (File.Exists(root))
            throw new MapDocumentException(MapDocumentRefusal.DocumentStorageFormConflict,
                $"{directory}: a file already exists at this path. A tiled document is a directory, remove " +
                "the file or choose a different path.")
            { Path = root, DocumentForm = MapDocumentForm.Monolithic, ExpectedDocumentForm = MapDocumentForm.Tiled };

        Directory.CreateDirectory(root);
        using FileStream saveLock = MapTiledSaveLock.Acquire(root);

        string manifestPath = Path.Combine(root, ManifestName);
        if (doc.Tiles is null && File.Exists(manifestPath))
            throw new MapDocumentException(MapDocumentRefusal.DocumentLoadedIndexRequired,
                $"{directory}: refusing to write a document with no tile index over an existing tiled document. " +
                "Load it first (MapDocumentFile.LoadTiled) so the write knows which tiles exist.")
            { Path = root };

        if (doc.Tiles is { IsPartial: true } partial)
        {
            if (partial.SourceDirectory is not { } source || !SamePath(source, root))
                throw new MapDocumentException(MapDocumentRefusal.DocumentWindowTargetMismatch,
                    $"{directory}: this document is a window onto a larger world and may only be written back to " +
                    $"'{partial.SourceDirectory ?? "(nowhere: the index was built in memory)"}'.")
                { Path = root, SourceName = partial.SourceDirectory };
            if (doc.TileSize != partial.TileSize)
                throw new MapDocumentException(MapDocumentRefusal.DocumentWindowTileSizeMismatch,
                    $"{directory}: this document's tileSize ({doc.TileSize}) no longer matches the loaded " +
                    $"window's tileSize ({partial.TileSize}). Retiling rewrites every tile, and a partial " +
                    "save would write the new size over an index built for the old one, so every unloaded tile " +
                    "would silently keep the wrong size. Load the whole world first, then retile.")
                { Path = root, FieldPath = nameof(doc.TileSize), ActualNumber = doc.TileSize, ExpectedNumber = partial.TileSize };
        }

        byte[]? current;
        try { current = File.ReadAllBytes(manifestPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (doc.Tiles is { IsPartial: true })
                throw new MapDocumentException(MapDocumentRefusal.DocumentStaleWindow, $"{directory}: stale window, the current manifest cannot be read.", ex)
                { Path = manifestPath, ExpectedHash = doc.Tiles.ManifestSha256 };
            current = null;
        }
        if (doc.Tiles is { IsPartial: true } generation &&
            (current is null || !string.Equals(generation.ManifestSha256, HashManifest(current), StringComparison.Ordinal)))
            throw new MapDocumentException(MapDocumentRefusal.DocumentStaleWindow, $"{directory}: stale window, the manifest changed after this window was loaded.")
            { Path = manifestPath, ExpectedHash = generation.ManifestSha256, ActualHash = current is null ? null : HashManifest(current) };

        MapSurfaceTiledStore.Prepared surfaces = MapSurfaceTiledStore.Prepare(doc, root, packing);
        MapFoliagePreparedStorage foliage = MapFoliageStorage.Prepare(doc, root);

        // 2. Bucket and hash.
        MapSpatialIndex spatial = MapSpatialIndex.Build(doc);
        var entries = new List<MapTileEntry>(spatial.OccupiedTiles.Count);
        var compactBytes = new Dictionary<MapTileCoord, long>(spatial.OccupiedTiles.Count);
        foreach (MapTileCoord tile in spatial.OccupiedTiles)
        {
            MapTileLists lists = MapTileLists.Of(spatial, tile);
            if (lists.RowCount > save.Limits.TileRows) throw save.Limits.RowsWrite(lists.RowCount, directory, tile);
            entries.Add(new MapTileEntry(tile, MapDocumentHash.OfLists(lists, registry, out long bytes), Loaded: true));
            compactBytes.Add(tile, bytes);
        }

        if (doc.Tiles is { IsPartial: true } window)
        {
            GuardMovedContent(spatial, window);
            foreach (MapTileEntry entry in window.Entries)
                if (!entry.Loaded) entries.Add(entry);
        }
        entries.Sort(static (a, b) => a.Coord.Z != b.Coord.Z ? a.Coord.Z.CompareTo(b.Coord.Z) : a.Coord.X.CompareTo(b.Coord.X));

        // 3. Read the previous manifest. The ONLY source of the previous per-tile hashes: never a directory
        //    listing, never a parse of a file name.
        DeleteQuietly(Path.Combine(root, ManifestTempName));
        PreviousManifest? previous = ReadPrevious(current);

        // Unchanged tiles are not written at all.
        MapTileEntry[] changed = entries.Where(entry => entry.Loaded && !(previous is { } p &&
            p.Scheme == MapDocumentHash.SchemeVersion && p.Hashes.TryGetValue(entry.Coord, out string? old) &&
            string.Equals(old, entry.Hash, StringComparison.Ordinal))).ToArray();

        // A file beyond its limit is refused here, before the first one is written.
        JsonSerializerOptions indented = MapDocumentFile.CreateOptions(registry, write: true);
        foreach (MapTileEntry entry in changed)
            if (compactBytes[entry.Coord] > save.Limits.TileBytes / IndentedGrowth)
            {
                long bytes = MapJsonBuffer.Measure(TileBody(MapTileLists.Of(spatial, entry.Coord), indented));
                if (bytes > save.Limits.TileBytes) throw save.Limits.TileWrite(bytes, directory, entry.Coord);
            }
        MapDocument manifestDoc = GlobalsOnly(doc);
        manifestDoc.Surfaces = new MapSurfaceSet();
        manifestDoc.Surfaces.Refs.AddRange(surfaces.Refs);
        MapJsonBuffer manifest = MapJsonBuffer.Of(
            ManifestBody(manifestDoc, entries, surfaces.Index.Directory, foliage.Index, indented), save.Limits.RootBytes);
        if (manifest.Length > save.Limits.RootBytes) throw save.Limits.ManifestWrite(manifest.Length, manifestPath);
        if (manifest.Containers > save.Limits.RootContainers) throw save.Limits.ManifestContainersWrite(manifest.Containers, manifestPath);

        // 4. Write changed tiles, at names nothing points at yet.
        var touchedShards = new HashSet<string>(StringComparer.Ordinal);
        foreach (MapTileEntry entry in changed)
        {
            save.OnStep?.Invoke(MapTiledSaveStep.BeforeTileWrite);
            WriteTile(root, entry.Coord, entry.Hash, MapTileLists.Of(spatial, entry.Coord), indented, save.Durability);
            touchedShards.Add(Normalize(MapTileFile.ShardPath(root, entry.Coord)));
            save.OnStep?.Invoke(MapTiledSaveStep.AfterTileWrite);
        }
        MapSurfaceTiledStore.Write(root, surfaces, save, touchedShards);
        MapFoliageStorage.Write(root, foliage, save, touchedShards);

        // 5. Commit: the manifest rename, and nothing before this mutated anything live.
        MapFoliageStorage.RequireUnchanged(doc, foliage);
        WriteThroughTemp(Path.Combine(root, ManifestTempName), moveTo: null, save.Durability, manifest.CopyTo);
        string manifestSha256 = HashManifest(File.ReadAllBytes(Path.Combine(root, ManifestTempName)));
        save.OnStep?.Invoke(MapTiledSaveStep.BeforeManifestRename);
        MapFoliageStorage.RequireUnchanged(doc, foliage);
        File.Move(Path.Combine(root, ManifestTempName), manifestPath, overwrite: true);
        FlushDirectories(root, touchedShards, save.Durability);
        save.OnStep?.Invoke(MapTiledSaveStep.AfterManifestRename);

        // 6. Sweep, after the commit. Skipped when the previous manifest could not be read: deleting files on
        //    the authority of a manifest that failed to parse is how a bad save turns into a lost world.
        if (previous is not null) Sweep(root, entries, surfaces.Keep.Concat(foliage.Keep).ToArray(), save);

        // The document now describes what is on disk. Refreshing the index here is what keeps
        // MapDocumentHash.OfWorld honest on an edited document: it reads stored hashes and never opens a
        // tile file, so a stale index would report the pre-edit world forever.
        doc.Surfaces.Refs.Clear();
        doc.Surfaces.Refs.AddRange(surfaces.Refs);
        doc.Tiles = new MapTileIndex(doc.TileSize, MapDocumentHash.SchemeVersion, root, entries, manifestSha256, surfaces.Index)
        { Foliage = doc.Foliage is null ? null : foliage.Index };
        if (doc.Foliage is { } set)
            doc.Foliage = new(set.PayloadVersion, set.Layers.Select(l => MapFoliageLayer.FromStorage(l,
                foliage.Index.Chunks.Where(c => c.LayerId == l.Id).Select(c => new MapFoliageChunkDigest(c.Key, c.Sha256)).ToArray(), l.Chunks)).ToArray());
    }

    static void GuardMovedContent(MapSpatialIndex spatial, MapTileIndex window)
    {
        foreach (MapTileCoord tile in spatial.OccupiedTiles)
        {
            if (!window.TryGet(tile, out MapTileEntry entry) || entry.Loaded) continue;
            var subject = Describe(spatial, tile);
            string what = subject.Description;
            throw new MapDocumentException(MapDocumentRefusal.DocumentUnloadedDestinationTile,
                $"{what} now falls in tile ({tile.X}, {tile.Z}), which this window did not load. Writing that " +
                "tile would replace its real content with just the moved item. Widen the window (set_window) " +
                "and save again.")
            { Tile = tile, EntityId = subject.EntityId, SubjectKind = subject.Kind, SculptTile = subject.SculptTile };
        }
    }

    static (string Description, string? EntityId, string Kind, MapTileCoord? SculptTile) Describe(MapSpatialIndex spatial, MapTileCoord tile)
    {
        foreach (MapPlacement p in spatial.PlacementsIn(tile)) return ($"placement '{p.Id}'", p.Id, "placement", null);
        foreach (MapSpawn s in spatial.SpawnsIn(tile)) return ($"spawn '{s.Id}'", s.Id, "spawn", null);
        foreach (MapPlayerSpawn s in spatial.PlayerSpawnsIn(tile)) return ($"player spawn '{s.Id}'", s.Id, "player spawn", null);
        foreach (MapSculptTile t in spatial.SculptTilesIn(tile)) return ($"sculpt tile ({t.TileX}, {t.TileZ})", null, "sculpt tile", new(t.TileX, t.TileZ));
        return ("content", null, "content", null);
    }

    /// <summary>The <c>$schema</c> annotations the writer emits. Relative, so a document directory that
    /// materialized the schemas beside itself resolves them, and absent schemas simply do not resolve rather
    /// than pointing at a URL that must stay alive. Never hashed.</summary>
    const string ManifestSchemaRef = "mapdoc.manifest.schema.json";
    const string TileSchemaRef = "../../mapdoc.tile.schema.json";

    static void WriteTile(string root, MapTileCoord coord, string hash, in MapTileLists lists,
                          JsonSerializerOptions options, MapSaveDurability durability)
    {
        Directory.CreateDirectory(MapTileFile.ShardPath(root, coord));
        string final = MapTileFile.PathOf(root, coord, hash);
        string temp = final + MapTileFile.TempSuffix;
        Action<Utf8JsonWriter> body = TileBody(lists, options);
        WriteThroughTemp(temp, final, durability, stream =>
        {
            using var writer = new Utf8JsonWriter(stream, MapJsonTextOptions.IndentedWriter);
            body(writer);
            writer.Flush();
        });
    }

    /// <summary>More than the indentation of a tile file can make of one byte of its compact text.</summary>
    const int IndentedGrowth = 16;

    static Action<Utf8JsonWriter> TileBody(MapTileLists lists, JsonSerializerOptions options) =>
        w => MapCanonical.WriteTileBody(w, lists, options, TileSchemaRef);

    static Action<Utf8JsonWriter> ManifestBody(MapDocument doc, List<MapTileEntry> entries,
                                               IReadOnlyList<MapDirectoryPageRef> surfaces, MapFoliageStorageIndex foliage, JsonSerializerOptions options) =>
        w =>
        {
            w.WriteStartObject();
            w.WriteString("$schema", ManifestSchemaRef);
            w.WriteNumber("formatVersion", doc.FormatVersion);
            w.WriteString("id", doc.Id);
            if (!string.IsNullOrEmpty(doc.DisplayName)) w.WriteString("displayName", doc.DisplayName);
            w.WriteNumber("schemeVersion", MapDocumentHash.SchemeVersion);
            MapCanonical.WriteGlobals(w, doc, options);
            MapCanonical.WriteNativeGlobals(w, doc, options, includeFoliage: false);
            if (doc.Foliage is { } set)
            {
                w.WritePropertyName("foliage"); MapFoliageStorage.WriteManifest(w, set, foliage);
            }
            w.WritePropertyName("surfaceStorage");
            JsonSerializer.Serialize(w, surfaces, options);
            w.WriteStartArray("tiles");
            foreach (MapTileEntry entry in entries)
            {
                w.WriteStartObject();
                w.WriteNumber("x", entry.Coord.X);
                w.WriteNumber("z", entry.Coord.Z);
                w.WriteString("hash", entry.Hash);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        };

    static void WriteThroughTemp(string temp, string? moveTo, MapSaveDurability durability,
                                 Action<Stream> body)
    {
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            body(stream);
            if (durability == MapSaveDurability.PowerFail) stream.Flush(flushToDisk: true);
        }
        if (moveTo is not null) File.Move(temp, moveTo, overwrite: true);
    }

    /// <summary>Best-effort directory fsync, so a rename is durable and not only ordered: the root (the
    /// manifest rename lands there), <c>tiles/</c> (a new shard directory's own creation is itself a rename
    /// into it), and every shard directory that received a tile-file rename this save. Linux and macOS only,
    /// via <see cref="UnixDirectorySync"/>: Windows has no directory-fsync primitive at all and NTFS orders
    /// metadata through its own journal instead, so there the guarantee is per-file flush only, never dressed
    /// up as anything stronger.</summary>
    static void FlushDirectories(string root, IReadOnlyCollection<string> touchedShards, MapSaveDurability durability)
    {
        if (durability != MapSaveDurability.PowerFail) return;
        if (OperatingSystem.IsWindows()) return;
        UnixDirectorySync.Flush(root);
        UnixDirectorySync.Flush(Path.Combine(root, MapTileFile.TilesDirectory));
        foreach (string shard in touchedShards) UnixDirectorySync.Flush(shard);
    }

    static void Sweep(string root, List<MapTileEntry> entries, IReadOnlyCollection<string> surfaceFiles, MapDocumentSaveOptions save)
    {
        var keep = new HashSet<string>(StringComparer.Ordinal);
        foreach (MapTileEntry entry in entries) keep.Add(Normalize(MapTileFile.PathOf(root, entry.Coord, entry.Hash)));
        foreach (string file in surfaceFiles) keep.Add(Normalize(file));

        string tiles = Path.Combine(root, MapTileFile.TilesDirectory);
        if (Directory.Exists(tiles))
            foreach (string file in Directory.EnumerateFiles(tiles, "*", SearchOption.AllDirectories))
                if (file.EndsWith(MapTileFile.TempSuffix, StringComparison.Ordinal) || !keep.Contains(Normalize(file)))
                {
                    save.OnStep?.Invoke(MapTiledSaveStep.DuringSweep);
                    DeleteReporting(file, save);
                }

        DeleteReporting(Path.Combine(root, ManifestTempName), save);
    }

    static void DeleteReporting(string path, MapDocumentSaveOptions save)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            save.OnSweepFailure?.Invoke($"could not delete '{path}': {ex.Message}");
        }
    }

    static void DeleteQuietly(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The previous occupied set and per-tile hashes, or null when there is no readable previous
    /// version. Deliberately parses only <c>schemeVersion</c> and <c>tiles</c>: a previous manifest whose
    /// globals no longer validate must not block a save that fixes them.</summary>
    static PreviousManifest? ReadPrevious(byte[]? manifestBytes)
    {
        if (manifestBytes is null) return null;
        try
        {
            if (Jsonc.ParseNode(DecodeManifest(manifestBytes)) is not JsonObject root) return null;
            _ = MapSurfaceTiledStore.ReadDirectory(root);
            var hashes = new Dictionary<MapTileCoord, string>();
            if (root["tiles"] is JsonArray array)
                foreach (JsonNode? node in array)
                {
                    if (node is not JsonObject o) return null;
                    if (o["x"] is not JsonValue xv || !xv.TryGetValue(out int x)) return null;
                    if (o["z"] is not JsonValue zv || !zv.TryGetValue(out int z)) return null;
                    if (o["hash"]?.GetValue<string>() is not { Length: > 0 } hash) return null;
                    hashes[new MapTileCoord(x, z)] = hash;
                }
            int scheme = root["schemeVersion"] is JsonValue sv && sv.TryGetValue(out int s) ? s : MapDocumentHash.SchemeVersion;
            return new PreviousManifest(scheme, hashes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException or MapDocumentException)
        {
            return null;
        }
    }

    sealed record PreviousManifest(int Scheme, Dictionary<MapTileCoord, string> Hashes);
}
