using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Serialization;
using static KhaozEngine.Tests.WorldData.MapReading.MapPageTrace;

namespace KhaozEngine.Tests.WorldData.MapReading;

/// <summary>C#'s reading of a map root as one answer row, without the check of the whole document.</summary>
internal static class MapRootReference
{
    internal static void Count(Exception ex, Dictionary<string, int>? places)
    {
        if (places is null) return;
        string? place = null;
        for (Exception? cause = ex; cause is not null; cause = cause.InnerException)
        {
            string? frame = cause.StackTrace?.Split('\n')
                .FirstOrDefault(line => line.TrimStart().StartsWith("at KhaozEngine.MapDoc.", StringComparison.Ordinal));
            if (frame is not null) place = frame.Trim();
        }
        place ??= ex.StackTrace?.Split('\n')[0].Trim() ?? "?";
        string name = ex is MapDocumentException document ? $"{document.Reason} {place}" : $"{ex.GetType().Name} {place}";
        places[name] = places.GetValueOrDefault(name) + 1;
    }

    // C# makes new serializer options for every call it takes them in, and building their metadata costs
    // milliseconds. The trace keeps one of each and leaves the files out, and compares a sample with the library.
    static readonly MapDocumentLoadOptions DefaultLoad = LoadOptions(custom: false);
    static readonly JsonSerializerOptions Indented = MapDocumentFile.CreateOptions(DefaultLoad.Registry, write: false);
    static readonly JsonSerializerOptions Compact = MapDocumentFile.CreateCompactOptions(DefaultLoad.Registry);

    static MapDocumentLoadOptions LoadOptions(bool custom)
    {
        var options = new MapDocumentLoadOptions();
        options.Migrations.Clear();
        if (custom) options.Registry.RegisterFeature("custom", typeof(CustomFeatureDoc), _ => null!);
        return options;
    }

    /// <summary>The forms are document, manifest and custom, a document of a game with a feature of its own.</summary>
    internal static string Answer(byte[] bytes, string form, Dictionary<string, int>? places = null) =>
        Answer(bytes, form, library: true, out _, places);

    /// <summary>Also says whether C#'s check of the whole document refused, which the reader does not make.</summary>
    internal static string Answer(byte[] bytes, string form, bool library, out bool wholeCheck,
        Dictionary<string, int>? places = null)
    {
        wholeCheck = false;
        try
        {
            if (form != "manifest") return Document(bytes, form == "custom", library);
            return library ? Manifest(bytes) : ManifestWithoutFiles(bytes, out wholeCheck);
        }
        catch (MapDocumentException ex)
        {
            Count(ex, places);
            return Refused(ex);
        }
        // Errors of C# that are no document refusal. The native reader refuses such a file as malformed.
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or NotSupportedException
            or ArgumentException or FormatException or NullReferenceException or KeyNotFoundException
            or OverflowException)
        {
            Count(ex, places);
            return Refused(new MapDocumentException(MapDocumentRefusal.SchemaMalformed, ex.Message));
        }
    }

    internal static string Text(byte[] bytes)
    {
        using var reader = new StreamReader(new MemoryStream(bytes), detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    // MapDocumentFile.LoadTextCore up to the validator, with no migration registered.
    static string Document(byte[] bytes, bool custom, bool library)
    {
        JsonObject root = Parse(Text(bytes));
        var options = custom ? LoadOptions(custom: true) : DefaultLoad;
        root = MapDocumentFile.Migrate(root, options, "x");
        MapDocumentMembers.Validate(root, "x");
        var patches = new MapSurfaceSet();
        MapSurfaceEmbedding.Read(root, patches);
        foreach (string name in root.Select(p => p.Key).Where(n => string.Equals(n, "surfacePatches", StringComparison.OrdinalIgnoreCase)).ToArray())
            root.Remove(name);
        MapDocument doc;
        try { doc = root.Deserialize<MapDocument>(custom ? MapDocumentFile.CreateOptions(options.Registry, write: false) : Indented)!; }
        catch (JsonException ex) { throw MapDocumentJsonErrors.Wrap(ex, "x", ex.Message); }
        foreach (var patch in patches.Patches) doc.Surfaces.Patches.Add(patch.Key, patch.Value);
        return Accepted(doc, manifest: false, options.Registry, library || custom);
    }

    static JsonObject Parse(string text)
    {
        try
        {
            JsonObject root = Jsonc.ParseNode(text) as JsonObject
                ?? throw new MapDocumentException(MapDocumentRefusal.SchemaObjectRequired, "root") { FieldPath = "$" };
            MapDocumentMembers.RequireUniqueMembers(root, "x");
            return root;
        }
        catch (JsonException ex) { throw MapDocumentJsonErrors.Wrap(ex, "x", ex.Message); }
    }

    // The manifest reader runs the validator too, so these cases are valid maps or refused before it.
    static string Manifest(byte[] bytes)
    {
        string folder = System.IO.Directory.CreateTempSubdirectory("khaoz-map-root-").FullName;
        try
        {
            File.WriteAllBytes(Path.Combine(folder, "map.json"), bytes);
            var options = new MapDocumentLoadOptions();
            options.Migrations.Clear();
            return Accepted(MapTiledFile.ReadManifest(folder, options, out _), manifest: true, options.Registry, library: true);
        }
        finally { System.IO.Directory.Delete(folder, recursive: true); }
    }

    // MapTiledFile.ReadManifest step by step, with the check of the whole document told apart.
    static string ManifestWithoutFiles(byte[] bytes, out bool wholeCheck)
    {
        wholeCheck = false;
        JsonObject root = Parse(Text(bytes));
        root = MapDocumentFile.Migrate(root, DefaultLoad, "x");
        MapDocumentMembers.ValidateManifest(root, "x");
        if (MapDocumentMembers.TryGetProperty(root, "foliage", out _)) return Manifest(bytes);
        int scheme = root["schemeVersion"] is JsonValue version && version.TryGetValue(out int number)
            ? number : MapDocumentHash.SchemeVersion;
        float sculpt = root["sculptCellSize"] is JsonValue size && size.TryGetValue(out float metres)
            ? metres : MapTerrainOverrides.DefaultCellSize;
        List<MapTileEntry> entries = Tiles(root);
        IReadOnlyList<MapDirectoryPageRef> pages = MapSurfaceTiledStore.ReadDirectory(root);
        foreach (string name in new[] { "schemeVersion", "sculptCellSize", "tiles", "surfaceStorage", "$schema" })
            root.Remove(name);
        MapDocument doc;
        try { doc = root.Deserialize<MapDocument>(Indented)!; }
        catch (JsonException ex) { throw MapDocumentJsonErrors.Wrap(ex, "x", ex.Message); }
        try { doc.TerrainOverrides = new MapTerrainOverrides(sculpt); }
        catch (ArgumentOutOfRangeException ex)
        {
            throw new MapDocumentException(float.IsFinite(sculpt) ? MapDocumentRefusal.ValueOutsideRange
                : MapDocumentRefusal.ValueNonfinite, "sculptCellSize", ex) { FieldPath = "$.sculptCellSize", ActualNumber = sculpt };
        }
        bool sound;
        try { sound = MapDocumentValidator.ValidateFindings(doc, DefaultLoad.Registry).Count == 0; }
        // The check of the whole document fails on some null lists with an error of its own.
        catch (Exception) { sound = false; }
        if (!sound)
        {
            wholeCheck = true;
            return "";
        }
        doc.Tiles = new MapTileIndex(doc.TileSize, scheme, "x", entries, "", new MapSurfaceStorageIndex(pages, doc.Surfaces.Refs));
        return Accepted(doc, manifest: true, DefaultLoad.Registry, library: false);
    }

    static List<MapTileEntry> Tiles(JsonObject root)
    {
        var entries = new List<MapTileEntry>();
        if (root["tiles"] is not JsonArray array) return entries;
        foreach (JsonNode? node in array)
        {
            string path = FormattableString.Invariant($"$.tiles[{entries.Count}]");
            if (node is not JsonObject tile)
                throw new MapDocumentException(MapDocumentRefusal.SchemaObjectRequired, "tile") { Index = entries.Count, FieldPath = path };
            int? x = tile["x"] is JsonValue first && first.TryGetValue(out int column) ? column : null;
            int? z = tile["z"] is JsonValue second && second.TryGetValue(out int line) ? line : null;
            string? hash = tile["hash"]?.GetValue<string>();
            if (x is null || z is null || string.IsNullOrEmpty(hash))
                throw new MapDocumentException(MapDocumentRefusal.SchemaValueRequired, "tile")
                { Index = entries.Count, FieldPath = path + (x is null ? ".x" : z is null ? ".z" : ".hash") };
            entries.Add(new MapTileEntry(new MapTileCoord(x.Value, z.Value), hash, Loaded: false));
        }
        return entries;
    }

    // MapDocumentHash.OfManifest with the kept options.
    internal static string ManifestDigest(MapDocument doc) => MapCanonical.HashHex(w =>
    {
        w.WriteStartObject();
        w.WriteNumber("formatVersion", doc.FormatVersion);
        w.WriteString("id", doc.Id);
        MapCanonical.WriteGlobals(w, doc, Compact);
        MapFoliageProjection.WriteProperty(w, doc.Foliage);
        w.WriteEndObject();
    });

    // MapSurfaceSemantics.RootDigest and MapSurfaceRootProjection.Digest with the kept options.
    internal static string NativeDigest(MapDocument document)
    {
        MapDocument root = MapTiledFile.GlobalsOnly(document);
        root.Surfaces = new MapSurfaceSet();
        foreach (MapSurfaceRef surface in document.Surfaces.Refs.OrderBy(s => s.Id, StringComparer.Ordinal))
        {
            bool unknown = document.Tiles?.Surfaces is { } index && index.Directory.Any(d => d.SurfaceId == surface.Id);
            var digests = new SortedDictionary<MapPatchKey, string>();
            foreach (var patch in document.Surfaces.Patches.Where(p => p.Key.SurfaceId == surface.Id))
                digests[patch.Key] = MapSurfaceSemantics.PatchDigest(patch.Value);
            root.Surfaces.Refs.Add(surface with { SemanticSha256 = unknown ? surface.SemanticSha256 : MapSurfaceSemantics.SurfaceDigest(surface, digests) });
        }
        root.NativeAssets = root.NativeAssets.OrderBy(a => a.Id, StringComparer.Ordinal).ToList();
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteNumber("formatVersion", root.FormatVersion);
            writer.WriteString("id", root.Id);
            MapCanonical.WriteGlobals(writer, root, Compact);
            MapCanonical.WriteNativeGlobals(writer, root, Compact);
            writer.WriteEndObject();
        }
        JsonNode node = JsonNode.Parse(stream.ToArray())!;
        using var sink = new MapCanonical.HashingBufferWriter();
        sink.Append("kemap/native-root/2\0"u8);
        using (var writer = new Utf8JsonWriter(sink)) MapSurfaceRootProjection.WriteNormalized(writer, node);
        return Convert.ToHexStringLower(sink.GetHashAndReset());
    }

    sealed class CustomFeatureDoc : MapFeature
    {
        public override string Type => "custom";
        public float Size { get; set; }
        public string? Label { get; set; }
    }

    static string Accepted(MapDocument doc, bool manifest, MapDocRegistry registry, bool library)
    {
        var row = new Row("D");
        row.Number(Bits(doc.TileSize));
        row.Number(Bits(manifest ? doc.TerrainOverrides!.CellSize : MapCanonical.SculptCellSizeOf(doc)));
        if (doc.Bounds is { } bounds)
        {
            row.Number(Bits(bounds.MinX));
            row.Number(Bits(bounds.MinZ));
            row.Number(Bits(bounds.MaxX));
            row.Number(Bits(bounds.MaxZ));
        }
        else row.Text(null);
        row.Text(doc.Id);
        row.Text(Digest(() => library ? MapDocumentHash.OfManifest(doc, registry) : ManifestDigest(doc)));
        row.Text(Digest(() => library ? MapSurfaceSemantics.RootDigest(doc) : NativeDigest(doc)));
        row.Number(doc.Surfaces.Patches.Count);
        foreach (MapPatchKey key in doc.Surfaces.Patches.Keys.Order())
        {
            row.Text(key.SurfaceId);
            row.Number(key.SlotX);
            row.Number(key.SlotZ);
        }
        row.Number(doc.Surfaces.Refs.Count(s => s is not null));
        foreach (MapSurfaceRef surface in doc.Surfaces.Refs.Where(s => s is not null))
        {
            row.Text(surface.Id);
            row.Number(surface.PaintPriority);
        }
        if (doc.Tiles is { } index)
        {
            row.Number(index.SchemeVersion);
            row.Items(index.Entries, tile =>
            {
                row.Number(tile.Coord.X);
                row.Number(tile.Coord.Z);
                row.Text(tile.Hash);
            });
            row.Items(index.Surfaces!.Directory, page =>
            {
                row.Text(page.SurfaceId);
                row.Rect(page.Covers.MinX, page.Covers.MinZ, page.Covers.MaxXExclusive, page.Covers.MaxZExclusive);
                row.Text(page.Sha256);
            });
        }
        return row.ToString();
    }

    static long Bits(float value) => BitConverter.SingleToUInt32Bits(value);

    // A refusal is kept with its reason. The other errors belong to a document that C#'s validator refuses.
    internal static string Digest(Func<string> compute)
    {
        try { return compute(); }
        catch (MapDocumentException ex) { return "refused:" + Refused(ex); }
        catch (Exception ex) when (ex is ArgumentException or NullReferenceException) { return "-"; }
    }

    // The fields by their native names, in the order of the names.
    internal static string Refused(MapDocumentException ex)
    {
        var fields = new SortedDictionary<string, string>(StringComparer.Ordinal);
        void Text(string name, string? value)
        {
            if (value is not null) fields[name] = Hex(value);
        }
        void Integer(string name, long? value)
        {
            if (value is { } number) fields[name] = number.ToString(CultureInfo.InvariantCulture);
        }
        void Key(string name, MapPatchKey? value)
        {
            if (value is { } key)
                fields[name] = FormattableString.Invariant($"{Hex(key.SurfaceId)},{key.SlotX},{key.SlotZ}");
        }
        Key("patch", ex.Patch);
        Key("expected_patch", ex.ExpectedPatch);
        Text("field_path", ex.FieldPath);
        Text("actual_text", ex.ActualText);
        Text("budget", ex.Budget);
        if (ex.Operation == "MapPrefabCapacity") Text("operation", ex.Operation);
        Text("record_id", ex.RecordId);
        Text("record_type", ex.RecordType?.Name);
        Text("enum_type", ex.EnumType?.Name);
        Text("surface_id", ex.SurfaceId);
        Text("actual_hash", ex.ActualHash);
        Text("expected_hash", ex.ExpectedHash);
        Text("subject_kind", ex.SubjectKind);
        Text("child_kind", ex.ChildKind?.ToString());
        Text("child_key", ex.Child?.Key);
        Text("child_key_kind", ex.Child?.Kind.ToString());
        Integer("actual_byte_count", ex.ActualByteCount);
        Integer("expected_byte_count", ex.ExpectedByteCount);
        Integer("actual_count", ex.ActualCount);
        Integer("expected_count", ex.ExpectedCount);
        Integer("actual_integer", ex.ActualInteger);
        Integer("previous_integer", ex.PreviousInteger);
        Integer("minimum_integer", ex.MinimumInteger);
        Integer("maximum_integer", ex.MaximumInteger);
        Integer("limit", ex.Limit);
        Integer("index", ex.Index);
        Integer("width", ex.Width);
        Integer("depth", ex.Depth);
        Integer("numerator", ex.Numerator);
        Integer("denominator", ex.Denominator);
        Integer("cell_x", ex.CellX);
        Integer("cell_z", ex.CellZ);
        Integer("actual_version", ex.ActualVersion);
        Integer("target_version", ex.TargetVersion);
        Integer("edge", (int?)ex.Edge);
        Integer("resolution_status", (int?)ex.ResolutionStatus);
        Integer("other_index", ex.OtherIndex);
        Integer("sculpt_tile_x", ex.SculptTile?.X);
        Integer("sculpt_tile_z", ex.SculptTile?.Z);
        Integer("tile_x", ex.Tile?.X);
        Integer("tile_z", ex.Tile?.Z);
        Integer("actual_number", ex.ActualNumber is { } value ? BitConverter.DoubleToInt64Bits(value) : null);
        Text("layer_id", ex.LayerId);
        Text("asset_id", ex.AssetId);
        Text("entity_id", ex.EntityId);
        Text("resource_id", ex.ResourceId);
        Text("space_id", ex.SpaceId);
        Text("policy_id", ex.PolicyId);
        Text("expected_policy_id", ex.ExpectedPolicyId);
        Integer("foliage_chunk_x", ex.FoliageChunk?.X);
        Integer("foliage_chunk_z", ex.FoliageChunk?.Z);
        Integer("minimum_number", ex.MinimumNumber is { } minimum ? BitConverter.DoubleToInt64Bits(minimum) : null);
        Integer("maximum_number", ex.MaximumNumber is { } maximum ? BitConverter.DoubleToInt64Bits(maximum) : null);
        Integer("reference_scope", (int?)ex.ReferenceScope);
        Integer("expected_reference_scope", (int?)ex.ExpectedReferenceScope);
        // Only text that is no JSON has a place that means something in the file.
        if (ex.InnerException?.GetType().Name == "JsonReaderException")
        {
            Integer("line_number", ex.LineNumber);
            Integer("byte_position_in_line", ex.BytePositionInLine);
        }
        if (ex.SupportedVersions is { Count: > 0 } versions) fields["supported_versions"] = string.Join(",", versions);
        return string.Concat(fields.Select(f => $"|{f.Key}={f.Value}").Prepend($"E|{(int)ex.Reason!.Value}"));
    }

    static string Hex(string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        int count = Math.Min(192, bytes.Length);
        while (count > 0 && count < bytes.Length && (bytes[count] & 0xc0) == 0x80) count--;
        return Convert.ToHexStringLower(bytes.AsSpan(0, count)) + (count < bytes.Length ? "+" : "");
    }
}
