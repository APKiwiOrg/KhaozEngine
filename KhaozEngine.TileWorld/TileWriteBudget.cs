using System;
using System.Collections.Generic;
using System.Text.Json;

namespace KhaozEngine.TileWorld;

internal struct TileWriteBudget(long bytes, long tokens)
{
    internal const int MiB = 1024 * 1024;
    internal const int RegionBytes = 64 * MiB;
    internal const int ManifestBytes = 128 * MiB;
    internal const int PrefabBytes = 128 * MiB;
    internal const int CatalogBytes = 64 * MiB;
    internal const int JsonTokens = 2_097_152;
    internal const int Planes = 256;
    internal const int PrefabSamples = 16_777_216;

    internal long Bytes { get; private set; } = bytes;
    internal long Tokens { get; private set; } = tokens;

    internal bool NeedsExact(int maxBytes) => Bytes > maxBytes || (Bytes > MiB && Tokens > JsonTokens);

    internal void Add(long byteCount, long tokenCount)
    {
        Bytes += byteCount;
        Tokens += tokenCount;
    }

    // One UTF-16 unit can take six output bytes as a JSON escape. Each array element also needs quotes and indentation.
    internal void Text(string? value) => Add(16L + 6L * (value?.Length ?? 0), 1);

    internal void Texts(IReadOnlyList<string>? values)
    {
        if (values is null) return;
        Add(32, 2);
        for (int i = 0; i < values.Count; i++) Text(values[i]);
    }

    internal void EncodedLayer(long byteCount)
    {
        if (byteCount != 0) Add(24L * ((byteCount + 2) / 3), 0);
    }

    internal void Marker(string? name, IReadOnlyList<string>? tags)
    {
        Add(160, 8);
        Text(name);
        Texts(tags);
    }

    internal static void Check(ReadOnlySpan<byte> payload, int maxBytes, string source, RegionCoord? region = null)
    {
        if (payload.Length > maxBytes) throw Limit(source, "bytes", payload.Length, maxBytes, region);
        if (payload.Length <= MiB) return;
        if (payload.StartsWith("\uFEFF"u8)) payload = payload[3..];
        var reader = new Utf8JsonReader(payload, new JsonReaderOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        });
        int count = 0;
        while (reader.Read())
            if (reader.TokenType is not (JsonTokenType.EndArray or JsonTokenType.EndObject) && ++count > JsonTokens)
                throw Limit(source, "jsonTokens", count, JsonTokens, region);
    }

    internal static TileWorldException Limit(string source, string field, long actual, long limit, RegionCoord? region = null) =>
        new(TileWorldRefusal.WorldFileLimitExceeded, $"{source}: {field} {actual} exceeds the limit of {limit}.")
        { SourceName = source, Region = region, Field = field, Actual = actual, Limit = limit };

    internal static TileWriteBudget Region(TileRegion region)
    {
        var budget = new TileWriteBudget(96, 11);
        foreach (var plane in region.Planes)
        {
            if (plane.IsEmpty) { budget.Add(5, 1); continue; }
            budget.Add(192, 13);
            budget.EncodedLayer(2L * (plane.Heights?.Length ?? 0));
            budget.EncodedLayer(2L * (plane.Underlay?.Length ?? 0));
            budget.EncodedLayer(2L * (plane.Overlay?.Length ?? 0));
            budget.EncodedLayer(plane.OverlayShape?.Length ?? 0);
            budget.EncodedLayer(plane.OverlayRotation?.Length ?? 0);
            budget.EncodedLayer(plane.Settings?.Length ?? 0);
        }
        foreach (var row in region.Objects)
        {
            budget.Add(256, 14);
            budget.Text(row.ArchetypeId);
            budget.Texts(row.Tags);
        }
        foreach (var row in region.Markers)
        {
            budget.Add(192, 8);
            budget.Text(row.Name);
            budget.Texts(row.Tags);
        }
        return budget;
    }

    internal static TileWriteBudget Manifest(TileWorldManifest manifest)
    {
        var budget = new TileWriteBudget(512, 27);
        budget.Text(manifest.Schema);
        budget.Text(manifest.Id);
        budget.Text(manifest.DisplayName);
        budget.Texts(manifest.CatalogPaths);
        foreach (var row in manifest.Regions)
        {
            budget.Add(128, 6);
            budget.Text(row.Hash);
        }
        foreach (var row in manifest.Markers) budget.Marker(row.Name, row.Tags);
        foreach (var row in manifest.FoliageLayers ?? [])
        {
            budget.Add(1024, 43);
            budget.Text(row.Id);
            budget.EncodedLayer(row.Density.LongLength);
            foreach (var archetype in row.Archetypes)
            {
                budget.Add(112, 4);
                budget.Text(archetype.Id);
            }
            if (row.AllowedUnderlays is { } materials) budget.Add(16L * materials.Count, materials.Count);
        }
        if (manifest.Clearance is { } clearance)
        {
            budget.Add(192, 10);
            budget.Text(clearance.MeshRoot);
            budget.Text(clearance.WaiverTag);
            foreach (var rule in clearance.Rules)
            {
                budget.Add(256, 6);
                budget.Text(rule.Name);
                budget.Texts(rule.SubjectTags);
                budget.Texts(rule.ObstacleTags);
            }
        }
        return budget;
    }

    internal static TileWriteBudget Prefab(TilePrefab prefab)
    {
        var budget = new TileWriteBudget(256, 14);
        budget.Text(prefab.Name);
        foreach (var plane in prefab.Planes ?? [])
        {
            if (plane is null) { budget.Add(12, 1); continue; }
            budget.Add(232, 13);
            budget.EncodedLayer(2L * (plane.HeightsRelative?.LongLength ?? 0));
            budget.EncodedLayer(2L * (plane.Underlay?.LongLength ?? 0));
            budget.EncodedLayer(2L * (plane.Overlay?.LongLength ?? 0));
            budget.EncodedLayer(plane.OverlayShape?.LongLength ?? 0);
            budget.EncodedLayer(plane.OverlayRotation?.LongLength ?? 0);
            budget.EncodedLayer(plane.Settings?.LongLength ?? 0);
        }
        foreach (var row in prefab.Objects ?? [])
        {
            if (row is null) { budget.Add(12, 1); continue; }
            budget.Add(256, 14);
            budget.Text(row.ArchetypeId);
            budget.Texts(row.Tags);
        }
        foreach (var row in prefab.Markers ?? [])
        {
            if (row is null) { budget.Add(12, 1); continue; }
            budget.Add(192, 8);
            budget.Text(row.Name);
            budget.Texts(row.Tags);
        }
        return budget;
    }
}
