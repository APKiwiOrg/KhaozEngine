using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.TileWorld;

internal readonly record struct TileReadScope(ImmutableArray<RegionCoord> Keys, byte Layers = 0, int Plane = -1,
    bool Objects = false, bool Markers = false, bool AllResidents = false, bool Header = false,
    bool Catalog = false, bool Foliage = false, bool Clearance = false)
{
    internal static TileReadScope Full => new([], TileRegionRows.AllLayers, Objects: true, Markers: true,
        AllResidents: true, Header: true, Catalog: true, Foliage: true, Clearance: true);

    internal bool IsValid => Layers <= TileRegionRows.AllLayers && Plane >= -1 &&
        (!AllResidents || Keys.IsDefaultOrEmpty) && (Header || (!Clearance && !Foliage));

    internal byte LayerMask(int plane) => Plane < 0 || Plane == plane ? Layers : (byte)0;
}

internal enum TileLiveIssue { None, NullPlane, InvalidResident, InvalidCatalogEntry }

internal sealed class TileLiveIndex
{
    internal static TileLiveIndex Empty { get; } = new([], null);
    private readonly Dictionary<RegionCoord, TileRegionImage> _regions = [];
    private readonly Dictionary<RegionCoord, string> _sources = [];

    internal TileLiveIndex(ReadOnlySpan<TileRegionImage> regions, TileManifestRows? manifest)
    {
        foreach (var row in regions) _regions.Add(row.Coord, row);
        if (manifest is not null)
            foreach (var row in manifest.Manifest.Regions) _sources.Add(new(row.Rx, row.Rz), row.Hash);
    }

    internal IEnumerable<RegionCoord> RegionKeys => _regions.Keys;
    internal IEnumerable<RegionCoord> SourceKeys => _sources.Keys;
    internal TileRegionImage? Region(RegionCoord key) => _regions.GetValueOrDefault(key);
    internal bool TryGetSource(RegionCoord key, out string? hash) => _sources.TryGetValue(key, out hash);
}

internal sealed class TileLiveImage
{
    private readonly TileWorldDocument _owner;
    private readonly TileReadScope _scope;
    private readonly TileManifestRows? _manifest;
    private readonly byte[]? _header;
    private readonly TileCatalogImage? _catalog;
    private readonly TileRegionImage[] _regions = [];
    internal TileLiveIndex Index { get; } = TileLiveIndex.Empty;

    internal TileLiveIssue Issue { get; }
    internal bool AllResidents { get; }
    internal ReadOnlySpan<byte> Header => _header;
    internal TileCatalogImage? Selection => _catalog;
    internal TileBlockAction CatalogAction { get; }
    internal ReadOnlySpan<byte> Catalog => _catalog is null ? default : _catalog.Rows;
    internal ReadOnlySpan<TileRegionImage> Regions => _regions;

    internal static TileLiveImage Capture(TileWorldDocument document, TileWorldCatalogs? catalog, in TileReadScope scope)
    {
        if (!scope.IsValid)
            throw new ArgumentException("Inconsistent tile read scope.", nameof(scope));
        return new(document, catalog, scope);
    }

    private TileLiveImage(TileWorldDocument document, TileWorldCatalogs? catalog, in TileReadScope scope)
    {
        _owner = document;
        _scope = scope;
        var selected = new Dictionary<RegionCoord, TileRegion?>();
        if (scope.AllResidents)
        {
            var entries = document.ResidentEntries();
            while (entries.MoveNext())
            {
                var (key, region) = entries.Current;
                if (region is null) { Issue = TileLiveIssue.InvalidResident; return; }
                selected.Add(key, region);
            }
        }
        else
        {
            foreach (var key in scope.Keys.AsSpan())
            {
                if (document.Regions.TryGetValue(key, out var region) && region is null)
                {
                    Issue = TileLiveIssue.InvalidResident;
                    return;
                }
                selected.TryAdd(key, region);
            }
        }
        foreach (var (key, region) in selected)
        {
            if (region is null) continue;
            if (key != region.Coord) { Issue = TileLiveIssue.InvalidResident; return; }
            for (int i = 0; i < region.Planes.Length; i++)
                if (scope.LayerMask(i) != 0 && region.Planes[i] is null) { Issue = TileLiveIssue.NullPlane; return; }
        }

        if (scope.Catalog && catalog is not null)
        {
            var rows = TileCatalogRows.Stage(catalog);
            if (rows is null) { Issue = TileLiveIssue.InvalidCatalogEntry; return; }
            _catalog = new(catalog, rows);
        }
        CatalogAction = !scope.Catalog ? TileBlockAction.Keep :
            catalog is null ? TileBlockAction.Clear : TileBlockAction.Replace;
        if (scope.Header)
        {
            _header = TileManifestRows.Stage(document, scope).Encode();
            _manifest = TileManifestRows.Decode(_header);
        }
        AllResidents = scope.AllResidents;
        _regions = new TileRegionImage[selected.Count];
        int index = 0;
        foreach (var (key, region) in selected)
        {
            var image = new TileRegionImage(key, region, scope);
            _regions[index++] = image;
        }
        Index = new(_regions, _manifest);
    }

    internal string ReadIdentity(ulong lease, TileCommit commit, khaoz_tiles_identity_kind kind) =>
        TileIdentityDigest.Read(lease, commit.Context, kind, _manifest, default);

    internal TileReadScope ScopeFor(TileWorldDocument document)
    {
        if (_owner != document || Issue != TileLiveIssue.None)
            throw new ArgumentException("A valid image of the tracked document is required.", nameof(document));
        return _scope;
    }

    internal bool CoversRequest(in TileReadScope scope) =>
        _scope == TileReadScope.Full ||
        (_scope == (scope with { Keys = _scope.Keys }) && _scope.Keys.AsSpan().SequenceEqual(scope.Keys.AsSpan()));

    internal bool HasResident(RegionCoord key) => Index.Region(key)?.Present == true;

    internal bool Matches(TileWorldDocument document, TileWorldCatalogs? catalog, in TileReadScope scope)
    {
        if (!scope.IsValid || Issue != TileLiveIssue.None || document != _owner) return false;
        if (scope.Header && (_manifest is null || !_manifest.Matches(document, scope))) return false;
        if (scope.Catalog && (CatalogAction == TileBlockAction.Keep ||
            (_catalog is null ? catalog is not null : !_catalog.Matches(catalog)))) return false;
        if (scope.AllResidents)
        {
            if (!AllResidents || _regions.Length != document.Regions.Count) return false;
            var entries = document.ResidentEntries();
            foreach (var row in _regions)
                if (!entries.MoveNext() || row.Coord != entries.Current.Key ||
                    !row.Matches(entries.Current.Value, scope)) return false;
        }
        else
        {
            foreach (var key in scope.Keys.AsSpan())
            {
                if (document.Regions.TryGetValue(key, out var region) && region is null) return false;
                if (Index.Region(key) is { } row)
                {
                    if (!row.Matches(region, scope)) return false;
                }
                else if (!AllResidents || region is not null) return false;
            }
        }
        return true;
    }

    internal static bool SameBits(float? a, float? b) => a.HasValue == b.HasValue &&
        BitConverter.SingleToUInt32Bits(a.GetValueOrDefault()) == BitConverter.SingleToUInt32Bits(b.GetValueOrDefault());
}

public sealed partial class TileWorldDocument
{
    internal Dictionary<RegionCoord, TileRegion>.Enumerator ResidentEntries() => _regions.GetEnumerator();
}
