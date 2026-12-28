using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using KhaozEngine.Serialization;
using static KhaozEngine.Native.Interop.khaoz_tiles_file_data_kind;

namespace KhaozEngine.TileWorld;

internal static class TileSaveConflict
{
    internal static TileWorldException ChangedFolder(TileSaveLock lease, TileSaveDestination destination) =>
        Describe(lease, destination, destination.Baseline?.Known.Hash, null, null);

    internal static TileWorldException Describe(TileSaveLock lease, TileSaveDestination destination,
        string? expected, string? actual, RegionCoord? payload)
    {
        var baseline = destination.Baseline;
        var old = baseline?.Attempted is { } attempt && HashEquals(expected, attempt.Hash)
            ? attempt : baseline?.Known;
        var (observedHash, observedRows, observedText) = Observe(lease);
        if (actual is not null && !HashEquals(actual, observedHash)) (observedRows, observedText) = (null, null);
        var diff = Compare(old, observedRows, observedText, payload);
        string details = $"Added: {List(diff.AddedRegions)}. Removed: {List(diff.RemovedRegions)}. " +
            $"Changed: {List(diff.ChangedRegions)}. Other manifest data: " +
            (diff.OtherManifestChanged ? "changed." : diff.RegionComparisonAvailable ? "unchanged." : "comparison unavailable.");
        string reason = destination.ReplacedFolder ? "the path now points to a different folder" : "the world changed on disk";
        return new(TileWorldRefusal.WorldChangedOnDisk,
            $"{TileRefusalDetails.Location(lease.Directory)}: {reason}. {details} Reload it, save a copy to another folder, " +
            "or explicitly replace it with the fully loaded world.")
        {
            WorldDirectory = lease.Directory, SourceName = TileWorldFile.ManifestPath(lease.Directory),
            ExpectedHash = expected ?? old?.Hash, ActualHash = actual ?? observedHash, Region = payload,
            SaveOutcome = TileWorldSaveOutcome.Refused, DiskChange = diff,
        };
    }

    private static TileWorldDiskChange Compare(TileSavedManifest? old, TileManifestRows? current, string? text,
        RegionCoord? payload)
    {
        List<RegionCoord> changed = payload is { } key ? [key] : [];
        if (old?.Rows is not { } oldRows || current is null)
            return new([], [], changed, otherManifestChanged: false, regionComparisonAvailable: false);
        var before = RegionHashes(oldRows);
        var after = RegionHashes(current);
        List<RegionCoord> added = [], removed = [];
        foreach (var (coord, hash) in after)
        {
            if (!before.TryGetValue(coord, out var previous)) added.Add(coord);
            else if (!HashEquals(hash, previous)) changed.Add(coord);
        }
        foreach (var coord in before.Keys)
            if (!after.ContainsKey(coord)) removed.Add(coord);
        bool other = OtherManifestChanged(old, current, text);
        return new(added, removed, changed, other, regionComparisonAvailable: true);
    }

    private static bool OtherManifestChanged(TileSavedManifest old, TileManifestRows current, string? text)
    {
        try
        {
            if (old.File is { } file && text is not null)
            {
                using var reader = new StreamReader(new MemoryStream(file.Read(KHAOZ_TILES_FILE_MANIFEST_BYTES), writable: false));
                if (WithoutRegions(reader.ReadToEnd()) is { } before && WithoutRegions(text) is { } after)
                    return !JsonNode.DeepEquals(before, after);
            }
        }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException or IOException) { }
        return !HeaderBytes(old.Rows!).AsSpan().SequenceEqual(HeaderBytes(current));
    }

    private static JsonObject? WithoutRegions(string text)
    {
        try
        {
            if (Jsonc.ParseNode(text) is not JsonObject obj) return null;
            string? regions = obj.Select(pair => pair.Key).FirstOrDefault(key =>
                StringComparer.OrdinalIgnoreCase.Equals(key, "regions"));
            if (regions is not null) obj.Remove(regions);
            return obj;
        }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException) { return null; }
    }

    private static byte[] HeaderBytes(TileManifestRows rows)
    {
        var m = rows.Manifest;
        return TileManifestRows.Stage(new()
        {
            Id = m.Id, DisplayName = m.DisplayName, TileSize = m.TileSize, PlaneCount = m.PlaneCount,
            PlaneHeight = m.PlaneHeight, NextObjectId = m.NextObjectId, CatalogPaths = m.CatalogPaths,
            Schema = m.Schema, FormatVersion = m.FormatVersion, FoliageLayers = m.FoliageLayers,
            Clearance = m.Clearance, Markers = m.Markers,
        }, "").Encode();
    }

    private static (string? Hash, TileManifestRows? Rows, string? Text) Observe(TileSaveLock lease)
    {
        string? hash = null;
        try
        {
            using var capture = TileManifestCapture.Read(lease.Directory, lease.AbsoluteDirectory);
            hash = capture.ReadRevision();
            var observed = capture.Open(null);
            return (hash, observed.Rows, capture.ReadOriginalText());
        }
        catch (Exception error) when (error is TileWorldException or ArgumentException or InvalidDataException)
        {
            return (hash, null, null);
        }
    }

    private static Dictionary<RegionCoord, string> RegionHashes(TileManifestRows rows) =>
        rows.Manifest.Regions.ToDictionary(row => new RegionCoord(row.Rx, row.Rz), row => row.Hash);

    private static string List(IReadOnlyList<RegionCoord> regions) =>
        regions.Count == 0 ? "none" : string.Join(", ", regions);

    private static bool HashEquals(string? a, string? b) => StringComparer.OrdinalIgnoreCase.Equals(a, b);
}
