using System;
using System.Collections.Generic;

namespace KhaozEngine.TileWorld;

/// <summary>A world opened from disk with regions materialised on demand: the manifest is read once, and each
/// region file is read, hash-checked and attached to <see cref="Document"/> the first time something asks for
/// it. The streaming client's entry point. <see cref="TileWorldFile.Load"/> is this plus load-everything.</summary>
public sealed class TileWorldSource
{
    readonly Dictionary<RegionCoord, string> _known;
    // The manifest's marker index, read once at Open. Keyed by name, which is document-unique, and holding the
    // manifest's own copy rather than a region's, because none of the regions is materialised yet.
    readonly Dictionary<string, TileMarker> _markers;

    /// <summary>The world directory this source reads from.</summary>
    public string Directory { get; }
    /// <summary>The document being filled in, header fields already populated from the manifest.</summary>
    public TileWorldDocument Document { get; }
    /// <summary>Every region the manifest lists, loaded or not.</summary>
    public IReadOnlyCollection<RegionCoord> KnownRegions { get; }

    /// <summary>Every marker the manifest indexes, in name order, without a region read. Empty for a world saved
    /// by an engine older than the index.</summary>
    public IReadOnlyCollection<string> Markers { get; }

    TileWorldSource(string directory, TileWorldDocument document, Dictionary<RegionCoord, string> known,
        Dictionary<string, TileMarker> markers)
    {
        Directory = directory; Document = document; _known = known; _markers = markers;
        KnownRegions = known.Keys;
        Markers = markers.Keys;
        // The back link the document needs to see the regions it does not hold, for the marker-name check in
        // TileWorldDocument.SetMarker. Last, so nothing hands out a half-built source.
        document.Source = this;
        if (_markers.Count != 0) document.Touch(TileWorldPart.Index);
    }

    internal (Dictionary<RegionCoord, string> Known, Dictionary<string, TileMarker> Markers) CopyIndex()
    {
        var markers = new Dictionary<string, TileMarker>(_markers.Count, StringComparer.Ordinal);
        foreach (var (name, marker) in _markers) markers.Add(name, marker.Copy());
        return (new(_known), markers);
    }

    internal Dictionary<string, TileMarker>.ValueCollection MarkerEntries => _markers.Values;

    internal bool MatchesIndex(List<TileWorldManifestMarker> rows)
    {
        if (_markers.Count != rows.Count) return false;
        int i = 0;
        foreach (var (_, marker) in _markers)
        {
            var row = rows[i++];
            if (row.Name != marker.Name || row.X != marker.X || row.Z != marker.Z || row.Plane != marker.Plane ||
                !TileValueEquality.SameTags(row.Tags, marker.Tags)) return false;
        }
        return true;
    }

    /// <summary>
    /// A marker by name, out of the manifest's index, with NO region read. What a client uses to find the spawn
    /// before it has streamed anything: <see cref="TileWorldDocument.FindMarker"/> walks LOADED regions only, so
    /// asking it first would mean materialising regions one at a time until one carried the marker and then
    /// unloading the ones that did not.
    /// <para>A COPY, so a caller that nudges the one it was handed changes nothing in the index and nothing in the
    /// region once that region is loaded. The index is derived from the regions, which stay the source of truth.</para>
    /// <para>Null for an unknown name, and for every name in a world saved by an engine older than the index. A
    /// world written by this engine always carries one, so the fallback a caller needs is the ordinary
    /// <see cref="TileWorldDocument.FindMarker"/> over loaded regions.</para>
    /// </summary>
    /// <param name="name">The marker's document-unique name.</param>
    public TileMarker? FindMarker(string name) =>
        name is not null && _markers.TryGetValue(name, out TileMarker? m) ? m.Copy() : null;

    /// <summary>Reads the manifest (migrating it when needed) and returns a source with no region loaded yet.</summary>
    public static TileWorldSource Open(string directory, TileWorldLoadOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        options ??= new TileWorldLoadOptions();
        TileWorldManifest m = TileWorldFile.ReadManifest(directory, options);
        var doc = CreateDocument(m);
        foreach (TileFoliageLayerDto layer in m.FoliageLayers ?? new List<TileFoliageLayerDto>())
            doc.SetFoliageLayer(TileWorldFile.FoliageFromDto(layer));
        if (m.Clearance is not null) doc.SetClearance(TileWorldFile.ClearanceFromDto(m.Clearance));
        var known = new Dictionary<RegionCoord, string>();
        foreach (TileWorldManifestRegion r in m.Regions)
        {
            var c = new RegionCoord(r.Rx, r.Rz);
            if (!known.TryAdd(c, r.Hash))
                throw new TileWorldException(TileWorldRefusal.ManifestRegionDuplicate,
                    $"{TileWorldFile.ManifestPath(directory)}: region {c} is listed twice")
                { SourceName = TileWorldFile.ManifestPath(directory), Region = c };
            doc.UnloadedRegionHashes[c] = r.Hash;
        }
        return new TileWorldSource(directory, doc, known, MarkerIndex(m.Markers));
    }

    internal static TileWorldSource FromRows(string directory, TileManifestRows header, IReadOnlyList<TileRegionRows> loaded)
    {
        var m = header.Manifest;
        var doc = CreateDocument(m);
        if (m.FoliageLayers is { } layers) doc.AttachFoliageRows(layers);
        if (m.Clearance is { } clearance) doc.SetClearance(TileClearanceSettings.FromRows(clearance));
        foreach (var body in loaded) doc.AttachRegion(body.Region);
        var known = new Dictionary<RegionCoord, string>(m.Regions.Count);
        foreach (var row in m.Regions)
        {
            var key = new RegionCoord(row.Rx, row.Rz);
            known.Add(key, row.Hash);
            if (doc.GetRegion(key) is null) doc.UnloadedRegionHashes.Add(key, row.Hash);
        }
        return new TileWorldSource(directory, doc, known, MarkerIndex(m.Markers));
    }

    static TileWorldDocument CreateDocument(TileWorldManifest m)
    {
        var doc = new TileWorldDocument
        {
            Id = m.Id,
            DisplayName = m.DisplayName,
            TileSize = m.TileSize,
            PlaneCount = m.PlaneCount,
            PlaneHeight = m.PlaneHeight,
            NextObjectId = m.NextObjectId,
        };
        // Keep the malformed-manifest diagnostic from List<T>.AddRange.
        ArgumentNullException.ThrowIfNull(m.CatalogPaths, "collection");
        doc.CatalogPaths.AddRange(m.CatalogPaths);
        return doc;
    }

    static Dictionary<string, TileMarker> MarkerIndex(List<TileWorldManifestMarker> rows)
    {
        var markers = new Dictionary<string, TileMarker>(StringComparer.Ordinal);
        foreach (TileWorldManifestMarker mk in rows)
            markers[mk.Name] = new TileMarker
            {
                Name = mk.Name,
                X = mk.X,
                Z = mk.Z,
                Plane = mk.Plane,
                Tags = mk.Tags,
            };
        return markers;
    }

    /// <summary>Materialises the region, checking its bytes against the manifest hash. Null when the manifest
    /// does not list it.</summary>
    public TileRegion? EnsureLoaded(RegionCoord c)
    {
        if (Document.GetRegion(c) is TileRegion loaded) return loaded;
        if (!_known.TryGetValue(c, out string? expectedHash)) return null;
        string path = TileWorldFile.RegionPath(Directory, c);
        byte[] bytes = TileWorldFile.ReadRegionBytes(Directory, c);
        string actual = TileWorldHash.OfRegionBytes(bytes);
        if (!string.Equals(actual, expectedHash, StringComparison.OrdinalIgnoreCase))
            throw new TileWorldException(TileWorldRefusal.RegionHashMismatch,
                $"{path}: region {c} hash {actual} does not match the manifest's {expectedHash} (torn write, or a hand edit that skipped the manifest)")
            { SourceName = path, Region = c, ActualHash = actual, ExpectedHash = expectedHash };
        TileRegion region = TileRegionFile.Parse(bytes, c, Document.PlaneCount, path);
        Document.AttachRegion(region);
        return region;
    }

    /// <summary>True when the manifest lists this region, loaded or not.</summary>
    public bool IsKnown(RegionCoord c) => _known.ContainsKey(c);

    /// <summary>True when this region is materialised in memory right now.</summary>
    public bool IsLoaded(RegionCoord c) => Document.GetRegion(c) is not null;

    /// <summary>Loads every known region touching the rect.</summary>
    public IReadOnlyList<TileRegion> EnsureLoaded(TileRect rect)
    {
        var result = new List<TileRegion>();
        if (rect.IsEmpty) return result;
        RegionCoord lo = RegionCoord.Of(rect.X, rect.Z), hi = RegionCoord.Of(rect.X1 - 1, rect.Z1 - 1);
        for (int rz = lo.Rz; rz <= hi.Rz; rz++)
            for (int rx = lo.Rx; rx <= hi.Rx; rx++)
                if (EnsureLoaded(new RegionCoord(rx, rz)) is TileRegion r) result.Add(r);
        return result;
    }

    /// <summary>Drops a clean region from memory, keeping its hash so a later save carries it through untouched.
    /// Refuses a dirty region: save first, or the edit is lost.</summary>
    public bool Unload(RegionCoord c)
    {
        TileRegion? r = Document.GetRegion(c);
        if (r is null) return false;
        if (r.Dirty)
            throw new TileWorldException(TileWorldRefusal.RegionDirty,
                $"region {c} has unsaved changes and cannot be unloaded")
            { Region = c };
        // A clean region can reflect a save made since Open, so refresh its hash and marker rows from the live region.
        string hash = TileWorldHash.OfRegionBytes(TileRegionFile.PreviewCanonical(r));
        var stale = IndexedMarkerNames(c);
        var refreshed = new Dictionary<string, TileMarker>(r.Markers.Count, StringComparer.Ordinal);
        foreach (TileMarker marker in r.Markers) refreshed[marker.Name] = marker.Copy();
        bool indexChanged = !SameIndexRows(stale, refreshed);
        if (indexChanged) _markers.EnsureCapacity(checked(_markers.Count - stale.Count + refreshed.Count));
        // Growing for a region that is listed would end the walk of a caller who unloads each of KnownRegions.
        if (!_known.ContainsKey(c)) _known.EnsureCapacity(checked(_known.Count + 1));
        Document.UnloadedRegionHashes.ReserveKnown();
        Document.UnloadedRegionHashes.ReserveDeparture();
        Document.TileTracking?.ReserveRecord(c, 3);
        Document.TileTracking?.Record(c, TileTransition.Compare);

        r.Trim();
        Document.DetachRegion(c);
        Document.UnloadedRegionHashes[c] = hash;
        _known[c] = hash;
        if (indexChanged)
        {
            foreach (string name in stale) _markers.Remove(name);
            foreach (var (name, marker) in refreshed) _markers[name] = marker;
            Document.Touch(TileWorldPart.Index);
        }
        Document.TileTracking?.Record(c, TileTransition.Unload);
        return true;
    }

    // Permanent deletion is exposed on the document, where document mutation lives. The source owns the
    // additional state that distinguishes deletion from a detach or safe unload.
    internal bool DeleteRegion(RegionCoord c)
    {
        if (!Document.Regions.ContainsKey(c) && !Document.UnloadedRegionHashes.ContainsKey(c) && !_known.ContainsKey(c))
            return false;
        var stale = IndexedMarkerNames(c);
        Document.UnloadedRegionHashes.ReserveDeparture();
        Document.TileTracking?.ReserveRecord(c, 1);

        bool loaded = Document.DetachRegion(c, deleted: true);
        if (!loaded) Document.UnloadedRegionHashes.Deleted(c);
        _known.Remove(c);
        foreach (string name in stale) _markers.Remove(name);
        if (stale.Count != 0) Document.Touch(TileWorldPart.Index);
        if (!loaded) Document.TileTracking?.Record(c, TileTransition.Delete);
        return true;
    }

    private List<string> IndexedMarkerNames(RegionCoord c)
    {
        var stale = new List<string>();
        foreach (KeyValuePair<string, TileMarker> entry in _markers)
            if (RegionCoord.Of(entry.Value.X, entry.Value.Z) == c) stale.Add(entry.Key);
        return stale;
    }

    private bool SameIndexRows(List<string> oldNames, Dictionary<string, TileMarker> refreshed)
    {
        if (oldNames.Count != refreshed.Count) return false;
        foreach (string name in oldNames)
        {
            var old = _markers[name];
            if (!refreshed.TryGetValue(name, out var next) || old.Coord != next.Coord ||
                !TileValueEquality.SameTags(old.Tags, next.Tags)) return false;
        }
        return true;
    }
}
