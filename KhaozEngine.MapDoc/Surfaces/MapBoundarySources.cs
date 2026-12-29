using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using KhaozEngine.MapDoc.Storage;

namespace KhaozEngine.MapDoc.Surfaces;

/// <summary>Source geometry and refusals owned by one operation over an acquired view.</summary>
internal sealed class MapBoundarySources(MapScopedSurfaces view)
{
    readonly record struct Entry(MapBoundaryPatchSource? Source, string? MissingDetail, ExceptionDispatchInfo? Error);

    readonly MapBoundaryCellCache _cells = new();
    Dictionary<MapPatchKey, Entry>? _entries;
    Dictionary<MapPatchKey, int>? _remaining;
    Dictionary<(MapPatchKey Anchor, string Id), MapPatchKey>? _chainSources;

    internal int RetainedVerticesForTests => _cells.RetainedVertices;

    internal void Plan<T>() where T : MapTopologyRecord
    {
        foreach (var (_, record) in PatchRecords())
            if (record is T typed) Plan(typed);
    }

    internal void Plan(MapTopologyRecord record) => Count(record, add: true);
    internal void Finish(MapTopologyRecord record) => Count(record, add: false);

    internal void PlanCornerOwners(MapSurfacePatch patch)
    {
        if (patch.CornerDependencies is { } dependencies)
            foreach (var dependency in dependencies) Count(dependency?.Owner?.Patch, add: true);
    }

    internal void FinishCornerOwners(MapSurfacePatch patch)
    {
        if (patch.CornerDependencies is { } dependencies)
            foreach (var dependency in dependencies) Count(dependency?.Owner?.Patch, add: false);
    }

    internal void Clear()
    {
        _cells.Clear();
        _entries?.Clear();
        _remaining?.Clear();
        _chainSources?.Clear();
    }

    void Count(MapTopologyRecord record, bool add)
    {
        if (!add && _remaining is null) return;
        switch (record)
        {
            case MapWallStrip strip:
                Count(ChainSource(strip.LowerChain), add);
                Count(ChainSource(strip.UpperChain), add);
                break;
            case MapCavePortal portal:
                Count(ChainSource(portal.BandBottom), add);
                if (portal.BandTop is { } top) Count(ChainSource(top), add);
                break;
            case MapSurfaceSeam seam:
                Count(seam.First?.Patch, add);
                Count(seam.Second?.Patch, add);
                break;
        }
    }

    MapPatchKey? ChainSource(MapRecordRef? reference) =>
        reference is not null && (_chainSources ??= IndexChainSources()).TryGetValue((reference.Anchor, reference.Id), out var source)
            ? source : null;

    Dictionary<(MapPatchKey Anchor, string Id), MapPatchKey> IndexChainSources()
    {
        var sources = new Dictionary<(MapPatchKey, string), MapPatchKey>();
        foreach (var (anchor, record) in PatchRecords())
            if (record is MapBoundaryChain { SourcePatch: { } source } chain)
                sources.TryAdd((anchor, chain.Id), source);
        return sources;
    }

    IEnumerable<(MapPatchKey Anchor, MapTopologyRecord Record)> PatchRecords()
    {
        foreach (var (key, _) in view.Witness.Present)
            if (view.TryAcquiredPatch(key, out var patch, out _) && patch is not null)
                foreach (var record in patch.Records)
                    yield return (key, record);
    }

    void Count(MapPatchKey? patch, bool add)
    {
        if (patch is not { } key) return;
        if (add)
        {
            var remaining = _remaining ??= new();
            remaining[key] = remaining.GetValueOrDefault(key) + 1;
        }
        else if (_remaining is { } remaining && remaining.TryGetValue(key, out int uses))
        {
            if (uses > 1) remaining[key] = uses - 1;
            else
            {
                remaining.Remove(key);
                if (_entries?.Remove(key, out Entry entry) == true && entry.Source is { } source)
                    _cells.Forget(source.Geometry);
            }
        }
    }

    internal MapChainResolution Resolve(MapBoundaryChain chain) =>
        MapBoundaryGeometry.ResolveChain(chain, view, preparedSource: null, sources: this);

    internal MapBoundaryPatchSource? Read(MapPatchKey key, out string? detail)
    {
        var entries = _entries ??= new();
        if (!entries.TryGetValue(key, out Entry entry))
        {
            try
            {
                var patch = MapBoundaryGeometry.ReadPatch(key, view, out var surface, out string? missingDetail);
                var source = patch is null ? null : new MapBoundaryPatchSource(surface!, patch, _cells);
                entry = new(source, missingDetail, null);
            }
            catch (Exception error) when (error is MapDocumentException or MapExactOverflowException or OverflowException)
            {
                entry = new(null, null, ExceptionDispatchInfo.Capture(error));
            }
            entries.Add(key, entry);
        }

        entry.Error?.Throw();
        detail = entry.MissingDetail;
        return entry.Source;
    }
}
