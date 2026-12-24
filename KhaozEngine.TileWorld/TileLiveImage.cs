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
    private readonly TileManifestImage? _manifest;
    private readonly TileCatalogImage? _catalog;
    private readonly TileRegionImage[] _regions = [];
    internal TileLiveIndex Index { get; } = TileLiveIndex.Empty;

    internal TileLiveIssue Issue { get; }
    internal bool AllResidents { get; }
    internal bool Full => _scope == TileReadScope.Full;
    internal bool HasHeader => _manifest is not null;
    internal ReadOnlySpan<byte> Header => _manifest is null ? default : _manifest.Rows;
    internal TileCatalogImage? Selection => _catalog;
    internal TileBlockAction CatalogAction { get; }
    internal ReadOnlySpan<byte> Catalog => _catalog is null ? default : _catalog.Rows;
    internal ReadOnlySpan<TileRegionImage> Regions => _regions;

    /// <summary>Freezes the scope. A full capture uses the parts of the basis again that still belong to the same objects and are equal.</summary>
    internal static TileLiveImage Capture(TileWorldDocument document, TileWorldCatalogs? catalog, in TileReadScope scope,
        TileLiveImage? basis = null)
    {
        if (!scope.IsValid)
            throw new ArgumentException("Inconsistent tile read scope.", nameof(scope));
        return new(document, catalog, scope, basis);
    }

    private TileLiveImage(TileWorldDocument document, TileWorldCatalogs? catalog, in TileReadScope scope, TileLiveImage? basis)
    {
        _owner = document;
        _scope = scope;
        if (!Full) basis = null;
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
            if (basis?._catalog?.Matches(catalog) == true) _catalog = basis._catalog;
            else if (TileCatalogRows.Stage(catalog) is { } rows) _catalog = new(catalog, rows);
            else { Issue = TileLiveIssue.InvalidCatalogEntry; return; }
        }
        CatalogAction = !scope.Catalog ? TileBlockAction.Keep :
            catalog is null ? TileBlockAction.Clear : TileBlockAction.Replace;
        if (scope.Header)
            _manifest = basis?._manifest?.Matches(document, scope) == true ? basis._manifest : new(document, scope);
        AllResidents = scope.AllResidents;
        _regions = new TileRegionImage[selected.Count];
        int index = 0;
        foreach (var (key, region) in selected)
        {
            // The baseline of an image knows its region object and is there only when the image holds all of it.
            _regions[index++] = basis?.Index.Region(key) is { Baseline: { } known } image && known.Matches(region!)
                ? image : new(key, region, scope);
        }
        Index = new(_regions, _manifest?.Frozen);
    }

    internal string ReadIdentity(ulong lease, TileCommit commit, khaoz_tiles_identity_kind kind) =>
        TileIdentityDigest.Read(lease, commit.Context, kind, _manifest?.Frozen, default);

    internal TileReadScope ScopeFor(TileWorldDocument document)
    {
        if (_owner != document || Issue != TileLiveIssue.None)
            throw new ArgumentException("A valid image of the tracked document is required.", nameof(document));
        return _scope;
    }

    internal bool CoversRequest(in TileReadScope scope) =>
        Full ||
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
