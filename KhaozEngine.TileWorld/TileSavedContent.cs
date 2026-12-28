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
    private ulong _checkedAt;
    private bool _matches = true;

    internal TileSavedContent(TileWorldDocument doc, TileRowWriter? writer = null)
    {
        _id = doc.Id; _name = doc.DisplayName; _tileSize = doc.TileSize; _planeHeight = doc.PlaneHeight;
        _planeCount = doc.PlaneCount; _catalogs = [.. doc.CatalogPaths]; _foliage = [.. doc.FoliageLayers];
        _clearance = doc.Clearance;
        _regions = new(doc.Regions.Count + doc.UnloadedRegionHashes.Count);
        foreach (var region in doc.LoadedRegions)
            _regions.Add(region.Coord, new(region, writer ??= new()));
        foreach (var key in doc.UnloadedRegionHashes.Keys) _regions.Add(key, null);
        At = doc.Now;
        _checkedAt = At;
    }

    internal ulong At { get; }

    internal bool Matches(TileWorldDocument doc)
    {
        if (_checkedAt != doc.Now)
        {
            _matches = Compare(doc);
            _checkedAt = doc.Now;
        }
        return _matches;
    }

    private bool Compare(TileWorldDocument doc)
    {
        if (!SameMetadata(doc) || _regions.Count != doc.Regions.Count + doc.UnloadedRegionHashes.Count) return false;
        foreach (var key in doc.UnloadedRegionHashes.Keys)
            if (!_regions.ContainsKey(key)) return false;
        TileRowWriter? writer = null;
        foreach (var region in doc.LoadedRegions)
        {
            if (!_regions.TryGetValue(region.Coord, out var old)) return false;
            if (region.EditedAt > At && (old is null || !old.Matches(region, writer ??= new()))) return false;
        }
        return true;
    }

    internal void RememberLoaded(TileRegion region)
    {
        if (_regions.TryGetValue(region.Coord, out var held) && held is null)
            _regions[region.Coord] = new(region, new());
    }

    internal bool RegionMatches(TileRegion region) =>
        _regions.TryGetValue(region.Coord, out var old) &&
        (region.EditedAt <= At || old?.Matches(region, new()) == true);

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
