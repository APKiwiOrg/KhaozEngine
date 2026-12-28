using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using KhaozEngine.TileWorld;

namespace KhaozEngine.Tests.TileWorld.Saves;

internal sealed class VersionedSaveWitness(SaveReceipt legacy, string scratch)
{
    private readonly ConcurrentQueue<string> _failures = new();
    private readonly ConcurrentDictionary<string, byte> _verified = new(StringComparer.Ordinal);

    internal IEnumerable<string> Failures => _failures.Order(StringComparer.Ordinal);
    internal bool Verified(string key) => _verified.ContainsKey(key);

    internal Action<Exception?> Watch(StartedSave save)
    {
        if (save.Saved is not TileWorldDocument doc) return static _ => { };
        var before = new Dictionary<RegionCoord, (DateTime Time, byte[] Bytes)>();
        if (!save.Force)
        {
            IReadOnlyList<TileWorldFileRegion> selected = [];
            try { selected = TileWorldFiles.Open(save.Folder).Regions; }
            catch (TileWorldException) { }
            foreach (var entry in selected)
            {
                var key = entry.Region;
                if (!doc.Regions.ContainsKey(key)) continue;
                string path = TileWorldFile.RegionPath(save.Folder, key);
                try
                {
                    byte[] bytes = File.ReadAllBytes(path);
                    if (StringComparer.OrdinalIgnoreCase.Equals(entry.Hash, TileWorldHash.OfRegionBytes(bytes)))
                        before.Add(key, (File.GetLastWriteTimeUtc(path), bytes));
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
        return refusal =>
        {
            if (refusal is not null && refusal is not TileWorldException { SaveOutcome: TileWorldSaveOutcome.SavedWithLeftovers })
                return;
            try { Check(save, doc, before); }
            catch (Exception error) { _failures.Enqueue($"{save.Key}: {error}"); }
        };
    }

    private void Check(StartedSave save, TileWorldDocument doc, Dictionary<RegionCoord, (DateTime Time, byte[] Bytes)> before)
    {
        string step = SaveReceipt.Escape(save.Key);
        string manifestKey = step + "/world.json";
        byte[] actualManifest = File.ReadAllBytes(TileWorldFile.ManifestPath(save.Folder));
        bool manifestChanged = DifferentFromLegacy(manifestKey, actualManifest);
        var world = TileWorldFiles.Open(save.Folder);
        var needsWitness = new Dictionary<RegionCoord, byte[]>();
        var retained = new Dictionary<RegionCoord, string>();
        foreach (var entry in world.Regions)
        {
            var key = entry.Region;
            string path = TileWorldFile.RegionPath(save.Folder, key);
            byte[] bytes = world.ReadRegionFile(key)!;
            string raw = TileWorldHash.OfRegionBytes(bytes);
            if (!StringComparer.OrdinalIgnoreCase.Equals(raw, entry.Hash))
                _failures.Enqueue($"{save.Key}/{key}: the manifest names a different digest from its selected bytes.");
            if (!doc.Regions.ContainsKey(key)) continue;
            string fileKey = step + "/" + TileWorldFile.RegionsDirectoryName + "/" + TileWorldFile.RegionFileName(key);
            if (before.TryGetValue(key, out var old))
            {
                bool sameRaw = bytes.AsSpan().SequenceEqual(old.Bytes);
                bool rewritten = File.GetLastWriteTimeUtc(path) != old.Time;
                if (sameRaw && !rewritten) retained.Add(key, entry.Hash!);
                else if (rewritten && (sameRaw || SameCanonical(old.Bytes, key, doc.PlaneCount, path, bytes)))
                    _failures.Enqueue($"{save.Key}/{key}: a save without force rewrote an unchanged region.");
            }
            if (!retained.ContainsKey(key) && (manifestChanged || DifferentFromLegacy(fileKey, bytes)))
                needsWitness.Add(key, bytes);
        }
        if (!manifestChanged && needsWitness.Count == 0) return;

        string witness = Path.Combine(scratch, Guid.NewGuid().ToString("N"));
        try
        {
            TileWorldFile.SaveWithLock(Snapshot(doc), witness, force: true);
            foreach (var (key, bytes) in needsWitness)
            {
                string expected = TileWorldFile.RegionPath(witness, key);
                if (!bytes.AsSpan().SequenceEqual(File.ReadAllBytes(expected)))
                    _failures.Enqueue($"{save.Key}/{key}: the finished region disagrees with the forced C# witness.");
                else
                    _verified.TryAdd(step + "/" + TileWorldFile.RegionsDirectoryName + "/" + TileWorldFile.RegionFileName(key), 0);
            }
            if (doc.UnloadedRegionHashes.Count == 0)
            {
                var expected = JsonSerializer.Deserialize<TileWorldManifest>(
                    File.ReadAllBytes(TileWorldFile.ManifestPath(witness)), TileWorldJson.Manifest)!;
                foreach (var row in expected.Regions)
                    if (retained.TryGetValue(new(row.Rx, row.Rz), out string? raw)) row.Hash = raw;
                if (!actualManifest.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(expected, TileWorldJson.Manifest)))
                {
                    _failures.Enqueue($"{save.Key}: the finished manifest disagrees with the forced C# witness.");
                    return;
                }
            }
            _verified.TryAdd(manifestKey, 0);
        }
        finally
        {
            if (Directory.Exists(witness)) Directory.Delete(witness, recursive: true);
        }
    }

    private bool DifferentFromLegacy(string key, byte[] bytes) =>
        !legacy.Answers.TryGetValue(key, out string? row) ||
        !row.EndsWith(" " + TileWorldHash.OfRegionBytes(bytes), StringComparison.Ordinal);

    private static bool SameCanonical(byte[] before, RegionCoord key, int planes, string path, byte[] after)
    {
        try { return after.AsSpan().SequenceEqual(TileRegionFile.PreviewCanonical(TileRegionFile.Parse(before, key, planes, path))); }
        catch (Exception error) when (error is TileWorldException or ArgumentException or InvalidOperationException) { return false; }
    }

    private static TileWorldDocument Snapshot(TileWorldDocument doc)
    {
        var copy = new TileWorldDocument
        {
            Id = doc.Id, DisplayName = doc.DisplayName, PlaneCount = doc.PlaneCount,
            TileSize = doc.TileSize, PlaneHeight = doc.PlaneHeight, NextObjectId = doc.NextObjectId,
        };
        copy.CatalogPaths.AddRange(doc.CatalogPaths);
        foreach (var layer in doc.FoliageLayers) copy.SetFoliageLayer(layer);
        copy.SetClearance(doc.Clearance);
        foreach (var (key, hash) in doc.UnloadedRegionHashes) copy.UnloadedRegionHashes.Add(key, hash);
        foreach (var source in doc.LoadedRegions)
        {
            var region = new TileRegion(source.Coord, source.Planes.Length);
            for (int i = 0; i < source.Planes.Length; i++) region.Planes[i] = source.Plane(i).Copy();
            region.Objects.AddRange(source.Objects.Select(item => item.Copy()));
            region.Markers.AddRange(source.Markers.Select(item => item.Copy()));
            copy.AttachRegion(region);
        }
        return copy;
    }
}
