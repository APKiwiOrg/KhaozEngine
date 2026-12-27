using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Serialization;
using static KhaozEngine.Tests.WorldData.MapReading.MapPageTrace;

namespace KhaozEngine.Tests.WorldData.MapReading;

/// <summary>C#'s reading of a map root as one answer row, without the check of the whole document.</summary>
internal static class MapRootReference
{
    /// <summary>How often each place of C# refused, gathered when a run asks for it.</summary>
    internal static Dictionary<string, int>? Places;

    static void Count(Exception ex)
    {
        if (Places is null) return;
        string place = ex.StackTrace?.Split('\n')[0].Trim() ?? "?";
        string name = ex is MapDocumentException document ? $"{document.Reason} {place}" : $"{ex.GetType().Name} {place}";
        Places[name] = Places.GetValueOrDefault(name) + 1;
    }

    /// <summary>The forms are document, manifest and custom, a document of a game with a feature of its own.</summary>
    internal static string Answer(byte[] bytes, string form) => Answer(bytes, form, out _);

    /// <summary>Also says whether C#'s check of the whole document refused, which the reader does not make.</summary>
    internal static string Answer(byte[] bytes, string form, out bool wholeCheck)
    {
        wholeCheck = false;
        try { return form == "manifest" ? Manifest(bytes) : Document(bytes, form == "custom"); }
        catch (MapDocumentException ex)
        {
            Count(ex);
            wholeCheck = ex.StackTrace?.Contains(nameof(MapDocumentValidator), StringComparison.Ordinal) == true;
            return Refused(ex);
        }
        // Errors of C# that are no document refusal. The native reader refuses such a file as malformed.
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or NotSupportedException
            or ArgumentException or FormatException or NullReferenceException or KeyNotFoundException
            or OverflowException)
        {
            Count(ex);
            return Refused(new MapDocumentException(MapDocumentRefusal.SchemaMalformed, ex.Message));
        }
    }

    static string Text(byte[] bytes)
    {
        using var reader = new StreamReader(new MemoryStream(bytes), detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    // MapDocumentFile.LoadTextCore up to the validator, with no migration registered.
    static string Document(byte[] bytes, bool custom)
    {
        JsonObject root = Parse(Text(bytes));
        var options = new MapDocumentLoadOptions();
        options.Migrations.Clear();
        if (custom) options.Registry.RegisterFeature("custom", typeof(CustomFeatureDoc), _ => null!);
        root = MapDocumentFile.Migrate(root, options, "x");
        MapDocumentMembers.Validate(root, "x");
        var patches = new MapSurfaceSet();
        MapSurfaceEmbedding.Read(root, patches);
        foreach (string name in root.Select(p => p.Key).Where(n => string.Equals(n, "surfacePatches", StringComparison.OrdinalIgnoreCase)).ToArray())
            root.Remove(name);
        MapDocument doc;
        try { doc = root.Deserialize<MapDocument>(MapDocumentFile.CreateOptions(options.Registry, write: false))!; }
        catch (JsonException ex) { throw MapDocumentJsonErrors.Wrap(ex, "x", ex.Message); }
        foreach (var patch in patches.Patches) doc.Surfaces.Patches.Add(patch.Key, patch.Value);
        return Accepted(doc, manifest: false, options.Registry);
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
            return Accepted(MapTiledFile.ReadManifest(folder, options, out _), manifest: true, options.Registry);
        }
        finally { System.IO.Directory.Delete(folder, recursive: true); }
    }

    sealed class CustomFeatureDoc : MapFeature
    {
        public override string Type => "custom";
        public float Size { get; set; }
        public string? Label { get; set; }
    }

    static string Accepted(MapDocument doc, bool manifest, MapDocRegistry registry)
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
        bool blocks = doc.Water is not null || doc.Prefabs is not null || doc.BuildingIntent is not null ||
            doc.NativeResourceTransforms is not null || doc.Foliage is not null;
        row.Text(blocks ? "?" : Digest(() => MapDocumentHash.OfManifest(doc, registry)));
        row.Text(blocks ? "?" : Digest(() => MapSurfaceSemantics.RootDigest(doc)));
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

    // A digest that C# cannot compute belongs to a document that its validator refuses.
    static string Digest(Func<string> compute)
    {
        try { return compute(); }
        catch (Exception) { return "-"; }
    }

    // The fields by their native names, in the order of the names.
    static string Refused(MapDocumentException ex)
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
        Text("record_id", ex.RecordId);
        Text("record_type", ex.RecordType?.Name);
        Text("enum_type", ex.EnumType?.Name);
        Text("surface_id", ex.SurfaceId);
        Text("actual_hash", ex.ActualHash);
        Text("expected_hash", ex.ExpectedHash);
        Text("subject_kind", ex.SubjectKind);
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
