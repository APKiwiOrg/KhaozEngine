using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Storage;

/// <summary>Sparse knowledge from one manifest. An unread covering page is never evidence of emptiness.</summary>
public sealed class MapSurfaceStorageIndex
{
    internal readonly Dictionary<string, IReadOnlyList<MapIndexPageRef>> DirectoryPages = new(StringComparer.Ordinal);
    internal readonly Dictionary<string, IReadOnlyList<MapSurfaceIndexEntry>> IndexPages = new(StringComparer.Ordinal);
    readonly Dictionary<string, MapDirectoryPageRef> _directoryLocations = new(StringComparer.Ordinal);
    readonly Dictionary<string, (string Surface, MapIndexPageRef Page)> _indexLocations = new(StringComparer.Ordinal);
    internal readonly SortedDictionary<MapPatchKey, MapSurfaceIndexEntry> ByKey = new();
    internal readonly Dictionary<MapPatchKey, MapSurfacePatch> Baselines = new();
    internal readonly List<MapSurfaceRef> OriginalRefs;
    readonly MapSurfacePageLookup _lookup;

    internal MapSurfaceStorageIndex(IEnumerable<MapDirectoryPageRef> directory, IEnumerable<MapSurfaceRef> refs)
    {
        var indexed = directory.Select((page, index) => (Page: page, Index: index))
            .OrderBy(d => d.Page.SurfaceId, StringComparer.Ordinal)
            .ThenBy(d => d.Page.Covers.MinZ).ThenBy(d => d.Page.Covers.MinX).ToArray();
        Directory = Array.AsReadOnly(indexed.Select(d => d.Page).ToArray());
        OriginalRefs = CopyRefs(refs);
        _lookup = new MapSurfacePageLookup(Directory);
        foreach (MapDirectoryPageRef page in Directory)
        {
            MapSurfacePages.Validate(page);
            if (!OriginalRefs.Any(s => s.Id == page.SurfaceId)) throw new MapDocumentException(MapDocumentRefusal.ReferenceMissing, "unknown storage surface")
            { SurfaceId = page.SurfaceId, SubjectKind = "surface", ExpectedHash = page.Sha256, FieldPath = "surfaceStorage" };
        }
        foreach (var surface in indexed.GroupBy(d => d.Page.SurfaceId))
        {
            var pages = surface.ToArray();
            for (int i = 0; i < pages.Length; i++)
                for (int j = i + 1; j < pages.Length; j++)
                    if (pages[i].Page.Covers.Overlaps(pages[j].Page.Covers)) throw new MapDocumentException(MapDocumentRefusal.StorageDirectoryPagesOverlap, "overlapping directory pages")
                    { SurfaceId = surface.Key, FieldPath = "surfaceStorage", Index = pages[i].Index, OtherIndex = pages[j].Index };
        }
    }
    public IReadOnlyList<MapDirectoryPageRef> Directory { get; }
    internal IEnumerable<MapDirectoryPageRef> Covering(string surface, MapSlotRect slots, MapPageBudget? budget = null) =>
        _lookup.Covering(surface, slots, budget);
    public IReadOnlyList<MapDirectoryPageRef> ReadDirectoryPages => Array.AsReadOnly(Directory
        .Where(d => DirectoryCacheStatus(d) == MapPatchStatus.Present).ToArray());
    IEnumerable<(string Surface, MapIndexPageRef Page)> IndexReferences =>
        _directoryLocations.Values.SelectMany(dir => DirectoryPages[dir.Sha256].Select(page => (dir.SurfaceId, page)));

    public IReadOnlyList<MapIndexPageRef> ReadIndexPages => Array.AsReadOnly(IndexReferences
        .Where(reference => IndexCacheStatus(reference.Surface, reference.Page) == MapPatchStatus.Present)
        .Select(reference => reference.Page).ToArray());
    public int UnreadIndexPages => IndexReferences.Count(reference =>
        IndexCacheStatus(reference.Surface, reference.Page) != MapPatchStatus.Present);
    public IReadOnlyList<MapSurfaceIndexEntry> Entries => Array.AsReadOnly(ByKey.Values.ToArray());
    public bool IsPartial => ReadDirectoryPages.Count != Directory.Count || UnreadIndexPages != 0 || ByKey.Values.Any(e => !e.Loaded);

    public MapPatchStatus StatusOf(MapPatchKey key)
    {
        if (ByKey.TryGetValue(key, out MapSurfaceIndexEntry? entry)) return entry.Loaded ? MapPatchStatus.Present : MapPatchStatus.Unloaded;
        foreach (MapDirectoryPageRef directory in Directory)
        {
            if (directory.SurfaceId != key.SurfaceId || !directory.Covers.Contains(key.SlotX, key.SlotZ)) continue;
            if (DirectoryCacheStatus(directory) != MapPatchStatus.Present) return MapPatchStatus.Unloaded;
            foreach (MapIndexPageRef page in DirectoryPages[directory.Sha256])
                if (page.Covers.Contains(key.SlotX, key.SlotZ) &&
                    IndexCacheStatus(directory.SurfaceId, page) != MapPatchStatus.Present) return MapPatchStatus.Unloaded;
        }
        return MapPatchStatus.KnownEmpty;
    }
    internal MapPatchStatus DirectoryCacheStatus(MapDirectoryPageRef page) =>
        _directoryLocations.TryGetValue(page.Sha256, out var verified)
            ? verified == page ? MapPatchStatus.Present : MapPatchStatus.Corrupt
            : MapPatchStatus.Unloaded;

    internal MapPatchStatus IndexCacheStatus(string surface, MapIndexPageRef page) =>
        _indexLocations.TryGetValue(page.Sha256, out var verified)
            ? verified == (surface, page) ? MapPatchStatus.Present : MapPatchStatus.Corrupt
            : MapPatchStatus.Unloaded;

    internal void AddDirectory(MapDirectoryPageRef page, IReadOnlyList<MapIndexPageRef> refs)
    {
        _directoryLocations.Add(page.Sha256, page);
        try { DirectoryPages.Add(page.Sha256, refs); }
        catch
        {
            _directoryLocations.Remove(page.Sha256);
            throw;
        }
    }

    internal void AddIndex(string surface, MapIndexPageRef page, IReadOnlyList<MapSurfaceIndexEntry> entries)
    {
        _indexLocations.Add(page.Sha256, (surface, page));
        try { IndexPages.Add(page.Sha256, entries); }
        catch
        {
            _indexLocations.Remove(page.Sha256);
            throw;
        }
        foreach (MapSurfaceIndexEntry entry in entries)
            if (!ByKey.TryAdd(entry.Key, entry)) throw new MapDocumentException(MapDocumentRefusal.IdentityDuplicate, "duplicate surface index key")
            { Patch = entry.Key, SubjectKind = "surface index key", ExpectedHash = page.Sha256 };
    }
    internal void Loaded(MapSurfacePatch patch)
    {
        ByKey[patch.Key] = ByKey[patch.Key] with { Loaded = true };
        Baselines[patch.Key] = patch.Clone();
    }
    internal MapSurfaceStorageIndex Clone()
    {
        var copy = new MapSurfaceStorageIndex(Directory, OriginalRefs);
        foreach (var page in DirectoryPages) copy.DirectoryPages.Add(page.Key, page.Value);
        foreach (var page in IndexPages) copy.IndexPages.Add(page.Key, page.Value);
        foreach (var page in _directoryLocations) copy._directoryLocations.Add(page.Key, page.Value);
        foreach (var page in _indexLocations) copy._indexLocations.Add(page.Key, page.Value);
        foreach (var entry in ByKey) copy.ByKey.Add(entry.Key, entry.Value);
        foreach (var patch in Baselines) copy.Baselines.Add(patch.Key, patch.Value.Clone());
        return copy;
    }
    internal static List<MapSurfaceRef> CopyRefs(IEnumerable<MapSurfaceRef> refs) => refs.Select(s => s with
    {
        IndoorSpan = s.IndoorSpan is { } span ? span with { DomainTags = Array.AsReadOnly(span.DomainTags.ToArray()) } : null,
    }).ToList();
}
