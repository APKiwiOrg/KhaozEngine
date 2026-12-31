using System;
using System.Collections.Generic;
using System.Linq;

namespace KhaozEngine.TileWorld;

internal sealed class TileSavedContent
{
    private readonly string _id, _name;
    private readonly float _tileSize, _planeHeight;
    private readonly int _planeCount;
    private readonly string[] _catalogs;
    private readonly TileFoliageLayer[] _foliage;
    private readonly TileClearanceSettings? _clearance;
    private readonly Dictionary<RegionCoord, TileSavedRegion?> _regions;
    // Several threads may ask while nobody writes, and an answer brings these sets up to date.
    private readonly object _sync = new();
    // Regions written since the last answer, and those that differed then.
    private readonly HashSet<RegionCoord> _pending = [];
    private readonly HashSet<RegionCoord> _different = [];
    private RegionCoord? _lastNoted;
    private ulong _checkedAt;
    private bool _matches = true;

    internal TileSavedContent(TileWorldDocument doc, TileRowWriter? writer = null)
    {
        _id = doc.Id; _name = doc.DisplayName; _tileSize = doc.TileSize; _planeHeight = doc.PlaneHeight;
        _planeCount = doc.PlaneCount; _catalogs = [.. doc.CatalogPaths]; _foliage = [.. doc.FoliageLayers];
        _clearance = doc.Clearance;
        _regions = new(doc.Regions.Count + doc.UnloadedRegionHashes.Count);
        try
        {
            foreach (var region in doc.LoadedRegions)
                _regions.Add(region.Coord, new(region, writer ??= new()));
            foreach (var key in doc.UnloadedRegionHashes.Keys) _regions.Add(key, null);
        }
        catch
        {
            foreach (var entry in _regions) entry.Value?.ReturnRows();
            throw;
        }
        At = doc.Now;
        _checkedAt = At;
    }

    internal ulong At { get; }

    internal bool Matches(TileWorldDocument doc)
    {
        lock (_sync) return Compare(doc);
    }

    private bool Compare(TileWorldDocument doc)
    {
        if (_checkedAt == doc.Now) return _matches;
        if (!SameMetadata(doc) || _regions.Count != doc.Regions.Count + doc.UnloadedRegionHashes.Count)
            return Answer(doc, false);

        TileRowWriter? writer = null;
        // A step can still be taken back, which writes nothing, so nothing is settled while one runs.
        if (doc.Step is not null)
        {
            foreach (var key in _different)
                if (!_pending.Contains(key)) return false;
            foreach (var key in _pending)
                if (!SameRegion(doc, key, ref writer)) return false;
            return true;
        }

        foreach (var key in _pending)
            if (SameRegion(doc, key, ref writer)) _different.Remove(key);
            else _different.Add(key);
        _pending.Clear();
        _lastNoted = null;
        return Answer(doc, _different.Count == 0);
    }

    private bool Answer(TileWorldDocument doc, bool matches)
    {
        if (doc.Step is not null) return matches;
        _checkedAt = doc.Now;
        return _matches = matches;
    }

    private bool SameRegion(TileWorldDocument doc, RegionCoord key, ref TileRowWriter? writer)
    {
        bool saved = _regions.TryGetValue(key, out var old);
        if (doc.GetRegion(key) is not { } region) return saved == doc.UnloadedRegionHashes.ContainsKey(key);
        return saved && (region.EditedAt <= At || (old is not null && old.Matches(region, writer ??= new())));
    }

    internal void Note(RegionCoord key)
    {
        if (_lastNoted == key) return;
        lock (_sync)
        {
            _pending.Add(key);
            _lastNoted = key;
        }
    }

    internal void RememberLoaded(TileRegion region)
    {
        if (_regions.TryGetValue(region.Coord, out var held) && held is null)
            _regions[region.Coord] = new(region, new());
    }

    private bool SameMetadata(TileWorldDocument doc) =>
        (doc.ChangedAt(TileWorldPart.Header) <= At ||
            (_id == doc.Id && _name == doc.DisplayName && TileValueEquality.SameBits(_tileSize, doc.TileSize) &&
             _planeCount == doc.PlaneCount && TileValueEquality.SameBits(_planeHeight, doc.PlaneHeight) &&
             doc.CatalogPaths.Items.SequenceEqual(_catalogs.AsSpan()))) &&
        (doc.ChangedAt(TileWorldPart.Foliage) <= At || SameFoliage(doc.FoliageLayers)) &&
        (doc.ChangedAt(TileWorldPart.Clearance) <= At || SameClearance(_clearance, doc.Clearance));

    private bool SameFoliage(IReadOnlyList<TileFoliageLayer> current)
    {
        if (_foliage.Length != current.Count) return false;
        if (_foliage.SequenceEqual(current)) return true;
        static byte[] Encode(IEnumerable<TileFoliageLayer> layers) => TileManifestRows.Stage(
            new() { FoliageLayers = layers.Select(TileWorldFile.FoliageToDto).ToList() }, "").Encode();
        return Encode(_foliage).AsSpan().SequenceEqual(Encode(current));
    }

    private static bool SameClearance(TileClearanceSettings? a, TileClearanceSettings? b) =>
        ReferenceEquals(a, b) || (a is not null && b is not null && a.MeshRoot == b.MeshRoot &&
            a.WaiverTag == b.WaiverTag && TileValueEquality.SameBits(a.CellSize, b.CellSize) &&
            a.Rules.SequenceEqual(b.Rules));
}
