using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Markers;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Water;
using KhaozEngine.Serialization;

namespace KhaozEngine.MapDoc;

/// <summary>Options for <see cref="MapDocumentFile.Load"/>: the feature registry, any format-version
/// migrations, and the opt-in tile-hash check. Migrations transform the raw JSON object from version N to
/// N+1 and must form a contiguous run up to <see cref="MapDocumentFile.CurrentFormatVersion"/> (checked at
/// load).</summary>
public sealed class MapDocumentLoadOptions
{
    public MapDocRegistry Registry { get; set; } = MapDocRegistry.CreateDefault();

    /// <summary>Re-derive every tile's canonical hash on a tiled read and fail when it disagrees with the
    /// manifest. Off by default, because verification means re-serializing the parsed tile canonically and
    /// that is exactly the per-load cost the tiled format exists to remove. Verification is a content check,
    /// not a hot path: <see cref="MapDocumentFile.VerifyTiled"/> is the whole-world form.</summary>
    public bool VerifyTileHashes { get; set; }

    internal readonly SortedDictionary<int, Func<JsonObject, JsonObject>> Migrations = new();

    internal MapFileLimits Limits { get; init; } = MapFileLimits.Shipped;

    /// <summary>Creates load options with the built-in format migrations pre-registered, so an on-disk
    /// document at any prior format version loads without the caller wiring the engine's own steps. A game
    /// may still register additional steps (for its own synthetic older versions) on top.</summary>
    public MapDocumentLoadOptions()
    {
        RegisterMigration(1, MigrateV1ToV2);
        RegisterMigration(2, MigrateV2ToV3);
        RegisterMigration(3, MapNativeMigration.Upgrade);
        RegisterMigration(4, MapSurfaceMigration.Upgrade);
        RegisterMigration(5, MapWaterMigration.Upgrade);
        RegisterMigration(6, MapPrefabMigration.Upgrade);
        RegisterMigration(7, MapMarkerMigration.Upgrade);
        RegisterMigration(8, MapFoliageMigration.Upgrade);
    }

    /// <summary>Registers the transform from <paramref name="fromVersion"/> to fromVersion + 1. The step does
    /// only the data change; the loader stamps formatVersion afterwards.</summary>
    /// <exception cref="ArgumentException">A step from this version is already registered.</exception>
    public void RegisterMigration(int fromVersion, Func<JsonObject, JsonObject> step)
    {
        ArgumentNullException.ThrowIfNull(step);
        if (Migrations.ContainsKey(fromVersion))
            throw new ArgumentException($"A migration from formatVersion {fromVersion} is already registered.", nameof(fromVersion));
        Migrations.Add(fromVersion, step);
    }

    /// <summary>v1 -> v2: v1 documents carried no sculpt layer (terrainOverrides was reserved and had to be
    /// absent or null), so a migrated v1 document simply has no overrides. Drop any placeholder null key so
    /// it deserializes as no sculpt layer and the terrain stays byte-identical to the analytic field.</summary>
    static JsonObject MigrateV1ToV2(JsonObject root)
    {
        if (root["terrainOverrides"] is null)
            root.Remove("terrainOverrides");
        return root;
    }

    /// <summary>v2 -> v3: stamps <see cref="MapDocumentFile.DefaultTileSize"/> and nothing else. Any default
    /// is as arbitrary as any other for a document that had no tile concept, so the rule is "deterministic
    /// and documented" rather than "derived".</summary>
    static JsonObject MigrateV2ToV3(JsonObject root)
    {
        root["tileSize"] = MapDocumentFile.DefaultTileSize;
        return root;
    }
}

/// <summary>Load/save for zone map documents, in both on-disk forms. Loading parses (JSONC-tolerant),
/// migrates old format versions, deserializes, and validates. Every failure throws
/// <see cref="MapDocumentException"/> with the source path: map documents are dev-authored content, so a bad
/// document fails a boot loudly instead of being quarantined.
/// <para><b>A document is either a single file or a directory, and both are first class.</b> Which form a
/// path holds is decided by what is on disk (<see cref="DetectForm"/>) or named by the caller
/// (<see cref="SaveAs"/>), and by nothing else. <b>No entry point here inspects a file extension</b>:
/// <c>Path.GetExtension("island.map")</c> is <c>".map"</c>, not empty, so an "extension-less path means
/// tiled" heuristic sends a directory named <c>island.map/</c> to a FILE write.</para></summary>
public static class MapDocumentFile
{
    /// <summary>The format version this engine build reads and writes. v2 added the
    /// <see cref="MapDocument.TerrainOverrides"/> sculpt/delta layer, and v3 added the root
    /// <see cref="MapDocument.TileSize"/>, which per-tile hashing needs even for a monolithic document or a
    /// monolithic and a tiled copy of the same world would hash differently. Version and layout are
    /// independent axes. v4 adds native metadata and separate playable bounds. v5 adds the support recipe
    /// and authored surface metadata. v6 adds bounded water. v7 adds rigid prefabs and standalone building intent. v8
    /// adds marker payload 2 with its height mode, support binding and archetype. v9 adds root foliage payload 1.</summary>
    public const int CurrentFormatVersion = 9;

    /// <summary>The document tile edge, in world meters, a document gets when it does not declare one (and
    /// what the v2 to v3 migration stamps). At a heavily authored density a fully authored 512 m tile is
    /// about the size of a whole hand-authored zone document today, which parses in tens of milliseconds on
    /// a worker thread. Smaller tiles multiply file count without making any single load meaningfully
    /// cheaper, and larger tiles push a single load past a frame budget.</summary>
    public const float DefaultTileSize = 512f;

    /// <summary><see cref="MapDocumentForm.Tiled"/> for an existing directory,
    /// <see cref="MapDocumentForm.Monolithic"/> for an existing file, <see cref="MapDocumentForm.None"/> for
    /// a path that does not exist. NEVER inspects the extension.</summary>
    public static MapDocumentForm DetectForm(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (Directory.Exists(path)) return MapDocumentForm.Tiled;
        if (File.Exists(path)) return MapDocumentForm.Monolithic;
        return MapDocumentForm.None;
    }

    /// <summary>Loads whichever form is at the path: a directory loads tiled (and fails loudly if it has no
    /// <c>map.json</c>), a file loads monolithic.</summary>
    public static MapDocument Load(string path, MapDocumentLoadOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (DetectForm(path) == MapDocumentForm.Tiled) return MapTiledFile.Load(path, window: null, options);

        options ??= new MapDocumentLoadOptions();
        string json;
        try { json = MapFileReader.Text(path, options.Limits.RootBytes, bytes => options.Limits.OneFileRead(bytes, path)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new MapDocumentException(MapDocumentRefusal.DocumentReadFailed, $"{path}: cannot read map document. {ex.Message}", ex)
            { SourceName = path, Path = path };
        }
        return LoadNamedText(json, options, path);
    }

    /// <summary>Loads the manifest plus every occupied tile.</summary>
    public static MapDocument LoadTiled(string directory, MapDocumentLoadOptions? options = null) =>
        MapTiledFile.Load(directory, window: null, options);

    /// <summary>Loads the manifest plus the tiles in the window. Unloaded tiles keep index entries, so the
    /// document knows they exist and a later <see cref="SaveTiled"/> to the SAME directory carries them
    /// through untouched.</summary>
    public static MapDocument LoadTiled(string directory, MapTileRect window, MapDocumentLoadOptions? options = null) =>
        MapTiledFile.Load(directory, window, options);

    public static MapDocument LoadText(string json, MapDocumentLoadOptions? options = null, string? sourcePath = null)
    {
        options ??= new MapDocumentLoadOptions();
        if (MapFileReader.IsLonger(json, options.Limits.RootBytes, out long bytes)) throw options.Limits.OneFileRead(bytes, sourcePath ?? "(inline)");
        return LoadNamedText(json!, options, sourcePath ?? "(inline)");
    }

    static MapDocument LoadNamedText(string json, MapDocumentLoadOptions options, string where)
    {
        try { return LoadTextCore(json, options, where); }
        catch (MapDocumentException ex) when (ex.SourceName is null)
        {
            // Every nested reader uses the same context copy, retaining its original text and typed refusal.
            throw ex.WithSourceName(where, ex.Message);
        }
    }

    static MapDocument LoadTextCore(string json, MapDocumentLoadOptions options, string where)
    {
        MapDocument doc = ReadTextContents(json, options, where);
        IReadOnlyList<MapDocumentFinding> findings = MapDocumentValidator.ValidateFindings(doc, options.Registry);
        if (findings.Count > 0)
            throw MapDocumentRefusalFactory.FromFinding(findings[0] with { SourceName = where }, $"{where}: invalid map document:\n  " + string.Join("\n  ", findings.Select(f => f.Message)), findings: findings);
        return doc;
    }

    /// <summary>Reads the document through deserialization before checking its authored relationships.</summary>
    internal static MapDocument ReadTextContents(string json, MapDocumentLoadOptions options, string where,
        JsonSerializerOptions? serializer = null)
    {
        using JsonDocument read = ParseRoot(json, options.Limits, where);
        JsonObject root = MigrateRoot(read, json, options, where, out JsonElement migrated);
        MapDocumentMembers.Validate(migrated, where);
        var patches = new MapSurfaceSet();
        MapSurfaceEmbedding.Read(root, patches);
        foreach (string name in root.Select(p => p.Key).Where(n => string.Equals(n, "surfacePatches", StringComparison.OrdinalIgnoreCase)).ToArray())
            root.Remove(name);

        MapDocument doc;
        try
        {
            doc = MapDocumentJsonErrors.RequireDeserializedValue(root.Deserialize<MapDocument>(serializer ?? CreateOptions(options.Registry, write: false)),
                $"{where}: document deserialized to null.", where);
        }
        catch (JsonException ex)
        {
            throw MapDocumentJsonErrors.Wrap(ex, where, $"{where}: {ex.Message}");
        }
        foreach (var patch in patches.Patches) doc.Surfaces.Patches.Add(patch.Key, patch.Value);

        return doc;
    }

    /// <summary>Parses the root of a document or a manifest, counts its objects and lists and refuses a name that an object has twice.</summary>
    internal static JsonDocument ParseRoot(string json, MapFileLimits limits, string where, bool manifest = false)
    {
        JsonDocument? document = null;
        try
        {
            document = Jsonc.ParseDocument(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new MapDocumentException(MapDocumentRefusal.SchemaObjectRequired, $"{where}: {(manifest ? "manifest" : "document")} root must be a JSON object.")
                { SourceName = where, FieldPath = "$" };
            if (MapJsonContainers.Of(json) is var count && count > limits.RootContainers) throw limits.ContainersRead(count, where, manifest);
            MapDocumentMembers.RequireUniqueMembers(document.RootElement, where);
            return document;
        }
        catch (Exception ex)
        {
            document?.Dispose();
            if (ex is JsonException) throw MapDocumentJsonErrors.Wrap(ex, where, $"{where}: invalid JSON. {ex.Message}");
            throw;
        }
    }

    /// <summary>Migrates a parsed root. <paramref name="migrated"/> is the parsed text itself where no step ran, so a map
    /// of the current version is checked without a copy.</summary>
    internal static JsonObject MigrateRoot(JsonDocument read, string json, MapDocumentLoadOptions options, string where, out JsonElement migrated)
    {
        JsonObject root = JsonObject.Create(read.RootElement, Jsonc.NodeOptions)!;
        int? version = root["formatVersion"] is JsonValue value && value.TryGetValue(out int number) ? number : null;
        // The steps copy the whole map, so an older one may be smaller only.
        if (version is { } older && older < CurrentFormatVersion && options.Migrations.ContainsKey(older) &&
            MapFileReader.IsLonger(json, options.Limits.ConvertedRootBytes, out long bytes)) throw options.Limits.ConvertedRead(bytes, older, where);
        root = Migrate(root, options, where);
        if (version == CurrentFormatVersion)
        {
            migrated = read.RootElement;
            return root;
        }
        // A step may have changed any node, so an older map is checked on a copy of its text.
        try { migrated = JsonSerializer.SerializeToElement(root); }
        catch (JsonException ex) { throw MapDocumentJsonErrors.Wrap(ex, where, $"{where}: invalid JSON. {ex.Message}"); }
        return root;
    }

    /// <summary>The version gate and the migration chain, shared by the monolithic loader and the tiled
    /// manifest reader so a manifest climbs exactly the same steps a whole document does.</summary>
    internal static JsonObject Migrate(JsonObject root, MapDocumentLoadOptions options, string where)
    {
        if (root["formatVersion"] is not JsonValue versionValue || !versionValue.TryGetValue(out int version))
            throw new MapDocumentException(MapDocumentRefusal.SchemaMemberMissing, $"{where}: missing or non-integer formatVersion.")
            { SourceName = where, FieldPath = "$.formatVersion" };

        if (version > CurrentFormatVersion)
            throw new MapDocumentException(MapDocumentRefusal.DocumentVersionUnsupported,
                $"{where}: formatVersion {version} is newer than this engine supports ({CurrentFormatVersion}). Update the engine.")
            { SourceName = where, FieldPath = "$.formatVersion", ActualVersion = version, SupportedVersions = [CurrentFormatVersion] };

        while (version < CurrentFormatVersion)
        {
            if (!options.Migrations.TryGetValue(version, out Func<JsonObject, JsonObject>? step))
                throw new MapDocumentException(MapDocumentRefusal.DocumentMigrationMissing,
                    $"{where}: formatVersion {version} needs a migration to {version + 1} and none is registered.")
                { SourceName = where, FieldPath = "$.formatVersion", ActualVersion = version, TargetVersion = version + 1 };
            root = step(root) ?? throw new MapDocumentException(MapDocumentRefusal.DocumentMigrationReturnedNull,
                $"{where}: migration from formatVersion {version} returned null.")
            { SourceName = where, FieldPath = "$.formatVersion", ActualVersion = version };
            version++;
            root["formatVersion"] = version;
        }
        return root;
    }

    /// <summary>Writes the monolithic form. A map above a limit of <see cref="MapDocumentLimits"/> is refused
    /// before the file is opened.</summary>
    public static void Save(MapDocument doc, string path, MapDocRegistry? registry = null) =>
        SaveWithin(MapFileLimits.Shipped, doc, path, registry);

    internal static void SaveWithin(MapFileLimits limits, MapDocument doc, string path, MapDocRegistry? registry = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        // The text is complete BEFORE the file is opened: a refusal must not truncate the target.
        MapJsonBuffer text = WholeBuffer(doc, registry, limits);
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        text.CopyTo(stream);
    }

    /// <summary>Writes the monolithic form as UTF-8 into a stream. The whole text is built first, in small
    /// pieces, so a map above <see cref="MapDocumentLimits.MaxRootBytes"/> is refused before the first byte
    /// reaches the stream.</summary>
    public static void SaveTo(MapDocument doc, Stream stream, MapDocRegistry? registry = null) =>
        SaveToWithin(MapFileLimits.Shipped, doc, stream, registry);

    internal static void SaveToWithin(MapFileLimits limits, MapDocument doc, Stream stream, MapDocRegistry? registry = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentNullException.ThrowIfNull(stream);
        WholeBuffer(doc, registry, limits).CopyTo(stream);
    }

    static MapJsonBuffer WholeBuffer(MapDocument doc, MapDocRegistry? registry, MapFileLimits limits)
    {
        registry ??= MapDocRegistry.CreateDefault();
        MapDocument writable = PrepareWholeWrite(doc, registry);
        MapJsonBuffer text = MapJsonBuffer.Of(
            writer => JsonSerializer.Serialize(writer, writable, CreateOptions(registry, write: true)), limits.RootBytes);
        if (text.Length > limits.RootBytes) throw limits.OneFileWrite(text.Length, doc.Id);
        return text.Containers <= limits.RootContainers ? text : throw limits.OneFileContainersWrite(text.Containers, doc.Id);
    }

    /// <summary>The monolithic form as one string. Kept because deep comparison in tests and existing
    /// consumers use it, and documented as SMALL DOCUMENTS ONLY: it is no longer the way to obtain bytes to
    /// hash (<see cref="MapDocumentHash.OfWorld"/> is). It has the limit of <see cref="Save"/>.</summary>
    public static string SaveText(MapDocument doc, MapDocRegistry? registry = null)
    {
        string text = WholeText(doc, registry);
        MapFileLimits limits = MapFileLimits.Shipped;
        if (MapFileReader.IsLonger(text, limits.RootBytes, out long bytes)) throw limits.OneFileWrite(bytes, doc.Id);
        if (MapJsonContainers.Of(text) is var count && count > limits.RootContainers) throw limits.OneFileContainersWrite(count, doc.Id);
        return text;
    }

    /// <summary>The monolithic text of a document that is not going to a file, without the limit of one.</summary>
    internal static string WholeText(MapDocument doc, MapDocRegistry? registry = null) =>
        SaveTextCore(doc, registry, MapSurfaceEmbedding.MaxPatches, MapSurfaceEmbedding.MaxEncodedBytes);

    /// <summary>Runs the real text save with per-call embedding limits, without changing shared defaults.</summary>
    internal static string SaveTextWithEmbeddingLimitsForTests(MapDocument doc, int maxPatches, long maxEncodedBytes) =>
        SaveTextCore(doc, null, maxPatches, maxEncodedBytes);

    static string SaveTextCore(MapDocument doc, MapDocRegistry? registry, int maxPatches, long maxEncodedBytes)
    {
        ArgumentNullException.ThrowIfNull(doc);
        registry ??= MapDocRegistry.CreateDefault();
        MapDocument writable = PrepareWholeWrite(doc, registry, maxPatches: maxPatches, maxEncodedBytes: maxEncodedBytes);
        return JsonSerializer.Serialize(writable, CreateOptions(registry, write: true));
    }

    /// <summary>Writes the tiled form: a directory holding <c>map.json</c> plus content-addressed tile files.
    /// Peak SERIALIZATION buffer is one tile, and a tile whose canonical hash is unchanged is not rewritten
    /// at all, so a windowed save over a huge world touches only what the author actually edited.</summary>
    public static void SaveTiled(MapDocument doc, string directory, MapDocRegistry? registry = null,
                                 MapDocumentSaveOptions? save = null) =>
        MapTiledFile.Save(doc, directory, registry ?? MapDocRegistry.CreateDefault(), save);

    /// <summary>Dispatches on <see cref="DetectForm"/>: a directory to <see cref="SaveTiled"/>, a file to
    /// <see cref="Save"/>, and a path that does not exist THROWS. What an editor or tool calls, so a document
    /// saves back in the form it opened. It never invents a form for a path that does not exist, because
    /// there is no honest way to guess one.</summary>
    public static void SaveAuto(MapDocument doc, string path, MapDocRegistry? registry = null,
                                MapDocumentSaveOptions? save = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        MapDocumentForm form = DetectForm(path);
        if (form == MapDocumentForm.None)
            throw new MapDocumentException(MapDocumentRefusal.DocumentSaveSourceMissing,
                $"{path}: nothing exists here, so this path has no form to save back into. Name one with SaveAs.")
            { Path = path, DocumentForm = form };
        SaveAs(doc, path, form, registry, save);
    }

    /// <summary>Writes in an EXPLICITLY named form, whatever is or is not already at the path. This is what a
    /// conversion verb calls. <see cref="MapDocumentForm.None"/> throws.</summary>
    public static void SaveAs(MapDocument doc, string path, MapDocumentForm form,
                              MapDocRegistry? registry = null, MapDocumentSaveOptions? save = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        switch (form)
        {
            case MapDocumentForm.Tiled: SaveTiled(doc, path, registry, save); break;
            case MapDocumentForm.Monolithic: Save(doc, path, registry); break;
            default:
                throw new MapDocumentException(MapDocumentRefusal.DocumentSaveFormInvalid,
                    $"{path}: MapDocumentForm.None is not a form a document can be written in.")
                { Path = path, DocumentForm = form };
        }
    }

    /// <summary>Re-derives every tile hash from its file and reports mismatches, plus orphan files under
    /// <c>tiles/</c> the manifest does not name, any stray <c>*.tmp</c> left by a crashed save, and ids
    /// duplicated across tiles. Empty means clean. Reports, never deletes.</summary>
    public static IReadOnlyList<string> VerifyTiled(string directory, MapDocRegistry? registry = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        return MapTiledFile.Verify(directory, registry ?? MapDocRegistry.CreateDefault());
    }

    /// <summary>Validates, refuses a partial document, and normalizes the sculpt block for a WHOLE-document
    /// write.
    /// <para>The partial-document guard is stated on the DOCUMENT, not on one writer, because the data-loss
    /// path is a windowed document reaching a whole-document writer: that write silently drops every unloaded
    /// tile and looks like a successful save. A save entry point added later inherits the guard by calling
    /// one of these.</para>
    /// <para>The normalization: an EMPTY sculpt block at the default cell size is written as no block at all,
    /// which is the same world (<see cref="MapRuntime.BuildSculpt"/> returns null for both) and the same hash
    /// (<see cref="MapDocumentHash"/> normalizes a null block to exactly that). It makes a round trip through
    /// the tiled form byte-stable, since the tiled reader always rebuilds a block header. An empty block at a
    /// NON-default cell size is kept, because that cell size is authored information a save must not
    /// silently drop.</para></summary>
    static MapDocument PrepareWholeWrite(MapDocument doc, MapDocRegistry registry, bool foliage = true,
        int maxPatches = MapSurfaceEmbedding.MaxPatches, long maxEncodedBytes = MapSurfaceEmbedding.MaxEncodedBytes)
    {
        if (doc.Tiles is { IsPartial: true })
            throw new MapDocumentException(MapDocumentRefusal.CompleteDocumentRequired,
                "refusing to write a windowed document as a whole document: it would silently drop every tile the " +
                "window did not load. Save it back to its own directory with SaveTiled, or load the whole world first.")
            { DocumentId = doc.Id, Operation = "SaveWholeDocument" };

        IReadOnlyList<MapDocumentFinding> findings = MapDocumentValidator.ValidateFindings(doc, registry);
        if (findings.Count > 0)
            throw MapDocumentRefusalFactory.FromFinding(findings[0], "refusing to save an invalid map document:\n  " + string.Join("\n  ", findings.Select(f => f.Message)), findings: findings);
        MapSurfaceEmbedding.Check(doc.Surfaces, maxPatches, maxEncodedBytes);
        MapSurfaceSaveGuard.Whole(doc.Surfaces);

        MapDocument copy = MapTiledFile.GlobalsOnly(doc);
        copy.Placements = doc.Placements;
        copy.Spawns = doc.Spawns;
        copy.PlayerSpawns = doc.PlayerSpawns;
        copy.TerrainOverrides = doc.TerrainOverrides is { IsEmpty: true, CellSize: MapTerrainOverrides.DefaultCellSize } ? null : doc.TerrainOverrides;
        copy.Surfaces = doc.Surfaces.Clone();
        copy.Foliage = foliage ? doc.Foliage?.Clone() : null;
        for (int i = 0; i < copy.Surfaces.Refs.Count; i++)
        {
            MapSurfaceRef surface = copy.Surfaces.Refs[i];
            copy.Surfaces.Refs[i] = surface with
            {
                SemanticSha256 = MapSurfaceSemantics.SurfaceDigest(surface,
                copy.Surfaces.Patches.Where(p => p.Key.SurfaceId == surface.Id)
                    .Select(p => new KeyValuePair<MapPatchKey, string>(p.Key, MapSurfaceSemantics.PatchDigest(p.Value))))
            };
        }
        return copy;
    }

    internal static JsonSerializerOptions CreateOptions(MapDocRegistry registry, bool write) =>
        BuildOptions(registry, indented: write);

    /// <summary>The compact, never-indented options the canonical hash is taken over. Distinct from the
    /// indented bytes on disk on purpose: indentation must never affect identity, because a format that
    /// sells itself as human-diffable will get hand-edited and reindented.</summary>
    internal static JsonSerializerOptions CreateCompactOptions(MapDocRegistry registry) =>
        BuildOptions(registry, indented: false);

    static JsonSerializerOptions BuildOptions(MapDocRegistry registry, bool indented)
    {
        JsonSerializerOptions options = MapJsonTextOptions.CreateSerializer(indented);
        options.PropertyNameCaseInsensitive = true;
        options.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        options.ReadCommentHandling = JsonCommentHandling.Skip;
        options.AllowTrailingCommas = true;
        options.AllowOutOfOrderMetadataProperties = true;
        // Omit nulls on write: absent means "default" (ground-snap Y, all-layers filter, no $schema),
        // and the JSON schema types $schema as string, so an emitted null would fail validation.
        options.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
        MapNativeJson.Configure(options);
        options.Converters.Add(new MapRationalJsonConverter());
        options.Converters.Add(new MapPatchKeyJsonConverter());
        options.Converters.Add(new JsonStringEnumConverter());
        options.Converters.Add(new MapFeatureConverter(registry));
        return options;
    }
}
