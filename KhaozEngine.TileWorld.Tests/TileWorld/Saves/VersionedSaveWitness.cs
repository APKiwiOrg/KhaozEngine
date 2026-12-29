using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KhaozEngine.TileWorld;

namespace KhaozEngine.Tests.TileWorld.Saves;

internal sealed class VersionedSaveWitness(IReadOnlyDictionary<string, string> legacy, WalkSaveHistory? walks = null)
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
            {
                if (walks?.AfterCut(save.Key) == true) _failures.Enqueue($"{save.Key}: the walk save was refused.");
                return;
            }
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
            if (DifferentFromLegacy(fileKey, bytes) || (manifestChanged && !retained.ContainsKey(key)))
                needsWitness.Add(key, bytes);
        }
        if (!manifestChanged && needsWitness.Count == 0) return;

        foreach (var (key, bytes) in needsWitness)
        {
            byte[] expected = TileRegionFile.PreviewCanonical(doc.Regions[key]);
            if (!bytes.AsSpan().SequenceEqual(expected) &&
                !(retained.ContainsKey(key) && SameCanonical(bytes, key, doc.PlaneCount,
                    TileWorldFile.RegionPath(save.Folder, key), expected)))
                _failures.Enqueue($"{save.Key}/{key}: the finished region disagrees with the forced C# witness.");
            else
                _verified.TryAdd(step + "/" + TileWorldFile.RegionsDirectoryName + "/" + TileWorldFile.RegionFileName(key), 0);
        }
        if (doc.UnloadedRegionHashes.Count == 0 &&
            !actualManifest.AsSpan().SequenceEqual(FrozenSavedWorldEncoder.Manifest(doc, retained)))
        {
            _failures.Enqueue($"{save.Key}: the finished manifest disagrees with the forced C# witness.");
            return;
        }
        _verified.TryAdd(manifestKey, 0);
    }

    private bool DifferentFromLegacy(string key, byte[] bytes) =>
        walks?.AfterCut(key) == true || (legacy.TryGetValue(key, out string? row)
            ? !row.EndsWith(" " + TileWorldHash.OfRegionBytes(bytes), StringComparison.Ordinal)
            : walks is null);

    private static bool SameCanonical(byte[] before, RegionCoord key, int planes, string path, byte[] after)
    {
        try { return after.AsSpan().SequenceEqual(TileRegionFile.PreviewCanonical(TileRegionFileOracle.Parse(before, key, planes, path))); }
        catch (Exception error) when (error is TileWorldException or ArgumentException or InvalidOperationException) { return false; }
    }

}
