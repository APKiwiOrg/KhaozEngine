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
    internal static string Answer(byte[] bytes, bool manifest)
    {
        try { return manifest ? Manifest(bytes) : Document(bytes); }
        catch (MapDocumentException ex) { return Refused(ex); }
        // Errors of C# that are no document refusal. The native reader refuses such a file as malformed.
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or NotSupportedException
            or ArgumentException or FormatException)
        {
            return Refused(new MapDocumentException(MapDocumentRefusal.SchemaMalformed, ex.Message));
        }
    }

    static string Text(byte[] bytes)
    {
        using var reader = new StreamReader(new MemoryStream(bytes), detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    // MapDocumentFile.LoadTextCore up to the validator, with no migration registered.
    static string Document(byte[] bytes)
    {
        JsonObject root = Parse(Text(bytes));
        var options = new MapDocumentLoadOptions();
        options.Migrations.Clear();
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
        return Accepted(doc, patches.Patches.Count != 0, manifest: false);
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
            return Accepted(MapTiledFile.ReadManifest(folder, options, out _), patches: false, manifest: true);
        }
        finally { System.IO.Directory.Delete(folder, recursive: true); }
    }

    static string Accepted(MapDocument doc, bool patches, bool manifest)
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
        row.Text(blocks ? "?" : Digest(() => MapDocumentHash.OfManifest(doc)));
        row.Text(blocks || patches ? "?" : Digest(() => MapSurfaceSemantics.RootDigest(doc)));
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

    static string Refused(MapDocumentException ex)
    {
        var row = new Row("E");
        row.Number((int)ex.Reason!.Value);
        row.Text(ex.FieldPath);
        row.Text(ex.ActualText);
        row.Text(ex.SurfaceId);
        row.Text(ex.SubjectKind);
        row.Text(ex.Budget);
        row.Text(ex.ExpectedHash);
        row.Number(ex.ActualVersion);
        row.Number(ex.TargetVersion);
        row.Number(ex.Index);
        row.Number(ex.OtherIndex);
        row.Number(ex.ActualInteger);
        row.Number(ex.MinimumInteger);
        row.Number(ex.MaximumInteger);
        row.Number(ex.Limit);
        row.Number(ex.ActualCount);
        row.Number(ex.ExpectedCount);
        row.Number(ex.Numerator);
        row.Number(ex.Tile?.X);
        row.Number(ex.Tile?.Z);
        row.Number(ex.SculptTile?.X);
        row.Number(ex.SculptTile?.Z);
        row.Number(ex.ActualNumber is { } number ? BitConverter.DoubleToInt64Bits(number) : null);
        return row.ToString();
    }
}
