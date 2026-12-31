using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.IO;

namespace KhaozEngine.TileWorld;

/// <summary>A world opened from disk with regions materialised on demand: the manifest is read once, and each
/// region file is read, hash-checked and attached to <see cref="Document"/> the first time something asks for
/// it. The streaming client's entry point. <see cref="TileWorldFile.Load"/> is this plus load-everything.</summary>
public sealed class TileWorldSource
{
    TileSourceTable<RegionCoord, string> _known;
    string _absoluteDirectory;
    // The manifest's marker index, read once at Open. Keyed by name, which is document-unique, and holding the
    // manifest's own copy rather than a region's, because none of the regions is materialised yet.
    TileSourceTable<string, TileMarker> _markers;
    ImmutableDictionary<RegionCoord, ImmutableHashSet<string>> _markersByRegion;
    bool _indexShared;

    internal TileSourceIndex CaptureIndex()
    {
        _indexShared = true;
        return new(_known, _markers, _markersByRegion, UsedStagedRegion);
    }

    internal void PutBackIndex(TileSourceIndex mark)
    {
        (_known, _markers, _markersByRegion, UsedStagedRegion) = (mark.Known, mark.Markers, mark.MarkersByRegion, mark.UsedStagedRegion);
        _indexShared = true;
    }

    private TileSourceIndex WritableIndex() => new(_indexShared ? _known.Fork() : _known,
        _indexShared ? _markers.Fork() : _markers, _markersByRegion, UsedStagedRegion);

    private void Apply(TileSourceIndex index)
    {
        (_known, _markers, _markersByRegion) = (index.Known, index.Markers, index.MarkersByRegion);
        _indexShared = false;
    }

    /// <summary>The directory this source reads from, updated when a home save commits.</summary>
    public string Directory { get; private set; }
    /// <summary>The document being filled in, header fields already populated from the manifest.</summary>
    public TileWorldDocument Document { get; }
    /// <summary>Every region the manifest lists, loaded or not.</summary>
    public IReadOnlyCollection<RegionCoord> KnownRegions { get; }
    /// <summary>True once a region for this source was loaded from a staging file.</summary>
    public bool UsedStagedRegion { get; private set; }

    /// <summary>Every marker the manifest indexes, in name order, without a region read. Empty for a world saved
    /// by an engine older than the index.</summary>
    public IReadOnlyCollection<string> Markers { get; }

    TileWorldSource(string directory, string absoluteDirectory, TileWorldDocument document, Dictionary<RegionCoord, string> known,
        Dictionary<string, TileMarker> markers)
    {
        Directory = directory;
        _absoluteDirectory = absoluteDirectory;
        Document = document;
        _known = TileSourceTable<RegionCoord, string>.From(known);
        _markers = TileSourceTable<string, TileMarker>.From(markers);
        _markersByRegion = GroupMarkers(markers);
        KnownRegions = new KeyView<RegionCoord, string>(() => _known);
        Markers = new KeyView<string, TileMarker>(() => _markers);
        // The back link the document needs to see the regions it does not hold, for the marker-name check in
        // TileWorldDocument.SetMarker. Last, so nothing hands out a half-built source.
        document.Source = this;
        if (_markers.Count != 0) document.Touch(TileWorldPart.Index);
    }

    internal IEnumerable<TileMarker> MarkerEntries => _markers.Values;

    private sealed class KeyView<TKey, TValue>(Func<TileSourceTable<TKey, TValue>> entries) :
        IReadOnlyCollection<TKey>, ICollection<TKey>
        where TKey : notnull
    {
        public int Count => entries().Count;
        public bool IsReadOnly => true;
        public bool Contains(TKey item) => entries().ContainsKey(item);
        public void CopyTo(TKey[] array, int arrayIndex)
        {
            ArgumentNullException.ThrowIfNull(array);
            ArgumentOutOfRangeException.ThrowIfNegative(arrayIndex);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(arrayIndex, array.Length);
            var table = entries();
            if (array.Length - arrayIndex < table.Count) throw new ArgumentException("The array has insufficient room.", nameof(array));
            foreach (var key in table.Keys) array[arrayIndex++] = key;
        }
        void ICollection<TKey>.Add(TKey item) => throw new NotSupportedException();
        bool ICollection<TKey>.Remove(TKey item) => throw new NotSupportedException();
        void ICollection<TKey>.Clear() => throw new NotSupportedException();
        public IEnumerator<TKey> GetEnumerator() => entries().Keys.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    internal sealed record PreparedIndex(string Directory, string AbsoluteDirectory, TileSourceIndex State, bool MarkersChanged);

    internal PreparedIndex PrepareIndex(string directory, string absoluteDirectory, TileWorldManifest manifest)
    {
        var regions = new Dictionary<RegionCoord, string>(manifest.Regions.Count);
        foreach (var row in manifest.Regions) regions.Add(new(row.Rx, row.Rz), row.Hash);
        var markers = MarkerIndex(manifest.Markers);
        var state = new TileSourceIndex(TileSourceTable<RegionCoord, string>.From(regions),
            TileSourceTable<string, TileMarker>.From(markers), GroupMarkers(markers), UsedStagedRegion);
        return new(directory, absoluteDirectory, state, !SameIndexRows(Markers, markers));
    }

    internal void Install(PreparedIndex index)
    {
        Directory = index.Directory;
        _absoluteDirectory = index.AbsoluteDirectory;
        Apply(index.State);
        if (index.MarkersChanged) Document.Touch(TileWorldPart.Index);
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
        string absoluteDirectory = Path.GetFullPath(directory);
        using var capture = TileManifestCapture.Read(directory, absoluteDirectory);
        var opened = capture.Open(options, trackSaveState: true);
        var source = FromRows(directory, opened.Rows, [], absoluteDirectory);
        source.TrackOpenedManifest(opened);
        return source;
    }

    internal void TrackOpenedManifest(TileLoadedManifest opened)
    {
        if (opened.SavedManifest is { } saved)
            Document.SaveState = TileSaveState.Opened(_absoluteDirectory, opened.Folder,
                new(saved.Revision, saved.Rows, saved.File, Document.Now));
    }

    internal static TileWorldSource FromRows(string directory, TileManifestRows header, IReadOnlyList<TileRegionRows> loaded,
        string? absoluteDirectory = null)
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
        return new TileWorldSource(directory, absoluteDirectory ?? Path.GetFullPath(directory), doc, known, MarkerIndex(m.Markers));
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
    public TileRegion? EnsureLoaded(RegionCoord c) => EnsureLoaded(c, TileRegionDiskReader.Load);

    internal TileRegion? EnsureLoaded(RegionCoord c, TileRegionReader read)
    {
        if (Document.GetRegion(c) is TileRegion loaded) return loaded;
        if (!_known.TryGetValue(c, out string? expectedHash)) return null;
        var (region, usedStaged) = read(Directory, _absoluteDirectory, c, expectedHash, Document.PlaneCount);
        Document.SavedContent?.RememberLoaded(region);
        Document.AttachRegion(region);
        UsedStagedRegion |= usedStaged;
        return region;
    }

    /// <summary>True when the manifest lists this region, loaded or not.</summary>
    public bool IsKnown(RegionCoord c) => _known.ContainsKey(c);

    internal string? AcknowledgedHash(RegionCoord c) => _known.TryGetValue(c, out var hash) ? hash : null;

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

    /// <summary>Unloads a region with an acknowledged home revision and keeps its saved file hash.</summary>
    public bool Unload(RegionCoord c)
    {
        TileRegion? r = Document.GetRegion(c);
        if (r is null) return false;
        var state = Document.SaveState;
        string? savedHash = AcknowledgedHash(c);
        if (r.Dirty || savedHash is null || r.EditedAt > state.SavedAt ||
            state.UnsettledHomeBaseline?.BothContainAcknowledgedHash(c, savedHash) == false)
            throw new TileWorldException(TileWorldRefusal.RegionDirty,
                $"region {c} has unsaved changes and cannot be unloaded")
            { Region = c };
        var stale = IndexedMarkerNames(c);
        var refreshed = new Dictionary<string, TileMarker>(r.Markers.Count, StringComparer.Ordinal);
        foreach (TileMarker marker in r.Markers) refreshed[marker.Name] = marker.Copy();
        bool indexChanged = !SameIndexRows(stale, refreshed);
        var index = WritableIndex();
        index = index with { Known = index.Known.Set(c, savedHash) };
        if (indexChanged) index = WithMarkers(index, stale, refreshed);
        Document.DetachRegion(c, savedHash: savedHash);
        Apply(index);
        if (indexChanged) Document.Touch(TileWorldPart.Index);
        return true;
    }

    // Permanent deletion is exposed on the document, where document mutation lives. The source owns the
    // additional state that distinguishes deletion from a detach or safe unload.
    internal bool DeleteRegion(RegionCoord c)
    {
        if (!Document.Regions.ContainsKey(c) && !Document.UnloadedRegionHashes.ContainsKey(c) && !_known.ContainsKey(c))
            return false;
        var stale = IndexedMarkerNames(c);
        var index = WritableIndex();
        index = WithMarkers(index with { Known = index.Known.Remove(c) }, stale, []);
        bool loaded = Document.DetachRegion(c, deleted: true);
        if (!loaded) Document.DeleteUnloadedRegion(c);
        Apply(index);
        if (stale.Count != 0) Document.Touch(TileWorldPart.Index);
        return true;
    }

    private List<string> IndexedMarkerNames(RegionCoord c)
    {
        if (!_markersByRegion.TryGetValue(c, out var names)) return [];
        return names.OrderBy(_markers.Position).ToList();
    }

    private static ImmutableDictionary<RegionCoord, ImmutableHashSet<string>> GroupMarkers(Dictionary<string, TileMarker> markers)
    {
        var byRegion = ImmutableDictionary.CreateBuilder<RegionCoord, ImmutableHashSet<string>>();
        foreach (var (name, marker) in markers)
        {
            var key = RegionCoord.Of(marker.X, marker.Z);
            byRegion[key] = (byRegion.TryGetValue(key, out var names) ? names : ImmutableHashSet<string>.Empty).Add(name);
        }
        return byRegion.ToImmutable();
    }

    private static TileSourceIndex WithMarkers(TileSourceIndex index, List<string> stale, Dictionary<string, TileMarker> refreshed)
    {
        var markers = index.Markers;
        var byRegion = index.MarkersByRegion;
        foreach (string name in stale)
        {
            DropName(name, markers[name]);
            markers = markers.Remove(name);
        }
        foreach (var (name, marker) in refreshed)
        {
            if (markers.TryGetValue(name, out var previous)) DropName(name, previous);
            var key = RegionCoord.Of(marker.X, marker.Z);
            byRegion = byRegion.SetItem(key, byRegion.GetValueOrDefault(key, ImmutableHashSet<string>.Empty).Add(name));
            markers = markers.Set(name, marker);
        }
        return index with { Markers = markers, MarkersByRegion = byRegion };

        void DropName(string name, TileMarker marker)
        {
            var key = RegionCoord.Of(marker.X, marker.Z);
            var names = byRegion[key].Remove(name);
            byRegion = names.IsEmpty ? byRegion.Remove(key) : byRegion.SetItem(key, names);
        }
    }

    private bool SameIndexRows(IReadOnlyCollection<string> oldNames, Dictionary<string, TileMarker> refreshed)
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
