using KhaozEngine.Diagnostics;
using DemandDiagnostics = KhaozEngine.Diagnostics.CapacityDemandDiagnostics;
using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;

namespace KhaozEngine.MapDoc.Storage;

internal interface IMapEffectiveSurfaceContext { MapEffectiveContext EffectiveContext { get; } }

/// <summary>Pinned local descriptors indexed by their transformed world bounds. Local keys stay local.</summary>
internal sealed class MapEffectiveSurfaceSource : IMapSurfaceAcquisitionSource, IMapEffectiveSurfaceContext
{
    internal const int MaxWindowRecords = 1536;
    internal const string WindowRecordsBudget = nameof(MaxWindowRecords);

    readonly IReadOnlyDictionary<MapPatchKey, MapExactRect> _bounds;
    readonly IReadOnlyList<(MapRecordRef Record, MapExactRect Bounds)> _records;
    internal int BoundCapacityForTests => ((Dictionary<MapPatchKey, MapExactRect>)_bounds).EnsureCapacity(0);
    internal IReadOnlyList<(MapRecordRef Record, MapExactRect Bounds)> RecordsForTests => _records;
    readonly int _recordCapacity;
    internal Scene.MapPreparationReservation? PreparationOwnership { get; }
    internal long IndexBytes => checked(128L + Surfaces.Sum(s => 136L + 8L * (s.IndoorSpan?.DomainTags.Count ?? 0)) +
        MapSurfaceSourcePreparation.DictionaryBytes(_bounds) +
        System.Runtime.CompilerServices.Unsafe.SizeOf<(MapRecordRef, MapExactRect)>() * (long)_recordCapacity + 32L * _records.Count);
    public MapEffectiveContext EffectiveContext { get; }
    public string SnapshotId => "effective:" + EffectiveContext.Digest;
    public string RootSha256 => EffectiveContext.Digest;
    public IReadOnlyList<MapSurfaceRef> Surfaces { get; }
    internal MapEffectiveSurfaceSource(MapEffectiveContext context, IReadOnlySet<string>? ownedSurfaces = null)
    {
        using var preparation = Scene.MapSceneAdmission.Current?.BeginPreparation();
        Scene.MapSceneAdmission.Current?.ReserveBytes(checked(1024L + context.Surfaces.Refs.Sum(s => 136L + 8L * (s.IndoorSpan?.DomainTags.Count ?? 0)) +
            512L * context.Surfaces.Patches.Values.Sum(p => (long)p.Records.Count)));
        MapSurfaceSourcePreparation.BeforeDictionary<MapPatchKey, MapExactRect>(context.Surfaces.Patches.Count);
        EffectiveContext = context;
        Surfaces = Array.AsReadOnly(context.Surfaces.Refs.Where(s => ownedSurfaces is null || ownedSurfaces.Contains(s.Id)).Select(MapAcquiredFacts.CopySurface).ToArray());
        _bounds = context.Surfaces.Patches.Values.Where(p => ownedSurfaces is null || ownedSurfaces.Contains(p.Key.SurfaceId)).ToDictionary(p => p.Key, Bounds);
        var records = new List<(MapRecordRef, MapExactRect)>();
        var stored = new MapStoredRecords(context.Surfaces);
        var places = new MapRecordShapes(id => context.Surface(id).Frame, context.Transform, stored.Find, _ => true);
        foreach (var patch in context.Surfaces.Patches.Values.Where(p => _bounds.ContainsKey(p.Key)))
            foreach (var record in context.RecordsOf(patch))
            {
                // The names that this asks for stay until the list is complete.
                MapTopologyRecord[] shapes = [.. Shapes(record, stored)];
                using var recordPreparation = Scene.MapSceneAdmission.Current?.BeginPreparation();
                Scene.MapSceneAdmission.Current?.ReserveBytes(checked(512L + 192L * shapes.Sum(MapSurfaceSourcePreparation.Vertices)));
                var points = shapes.SelectMany(places.Points).ToArray();
                if (points.Length != 0) records.Add((new(record.Id, patch.Key), MapEffectiveGeometry.Bounds(points)));
            }
        _records = records.AsReadOnly();
        _recordCapacity = records.Capacity;
        PreparationOwnership = preparation?.Complete(IndexBytes);
    }
    /// <summary>What gives a record its place: the record itself, the chains of a wall, and for a link all that carries it. A wall or a link that lacks one of them
    /// has no place, and only a window over its own patch says what is missing.</summary>
    static IEnumerable<MapTopologyRecord> Shapes(MapTopologyRecord record, MapStoredRecords stored)
    {
        if (record is not (MapWallStrip or MapVerticalLink)) return [record];
        MapTopologyRecord?[] carriers = [.. MapSurfaceReferences.Carriers(record).Select(stored.Find)];
        if (Array.Exists(carriers, c => c is null || record is MapWallStrip && c is not MapBoundaryChain)) return [];
        return carriers.Where(c => c is not MapVerticalLink).SelectMany(c => Shapes(c!, stored));
    }
    MapExactRect Bounds(MapSurfacePatch patch)
    {
        foreach (int cell in Enumerable.Range(0, patch.Width * patch.Depth))
        {
            int localX = cell % patch.Width, localZ = cell / patch.Width;
            if (!patch.IsPresent(localX, localZ)) continue;
            var polygon = MapEffectiveGeometry.CellPolygon(EffectiveContext, patch.Key, (localZ + patch.CellMinZ) * 64 + localX + patch.CellMinX);
            if (MapEffectiveGeometry.Area(polygon).Sign == 0)
                throw new MapDocumentException(MapDocumentRefusal.GeometryNotRepresentable,
                    "Collapsed effective cell is not representable.", new MapExactOverflowException())
                { SurfaceId = patch.Key.SurfaceId, Patch = patch.Key, CellX = localX, CellZ = localZ };
        }
        return MapEffectiveGeometry.Bounds(EffectiveContext.Surface(patch.Key.SurfaceId).Frame,
            EffectiveContext.Transform(MapPrefabChildKind.Surface, patch.Key.SurfaceId), patch);
    }
    public MapPatchRead ReadPatch(MapPatchKey key) => _bounds.ContainsKey(key) && EffectiveContext.Surfaces.Patches.TryGetValue(key, out var patch)
        ? new(key, MapPatchStatus.Present, patch.Clone(), EffectiveContext.PatchDigests.Of(patch), null, 0)
        : new(key, MapPatchStatus.KnownEmpty, null, null, null, 0);
    public MapPatchFindResult FindPatches(MapSurfaceScope scope)
    {
        using var session = OpenAcquisition(scope);
        return session.FindPatches();
    }
    public IMapSurfaceAcquisitionSession OpenAcquisition(MapSurfaceScope scope) => new Acquisition(this, scope);

    sealed class Acquisition : IMapSurfacePageVisitSession, IMapSurfaceWorkSession, IMapAppendOnlyPatchReservations,
        IMapDigestedPayloadSession, IMapPlacedSession
    {
        readonly MapPatchDigests _handed = new();
        public string? TakeDigest(MapSurfacePatch payload) => _handed.Take(payload);
        readonly MapEffectiveSurfaceSource _source;
        readonly MapSurfaceScope _scope;
        readonly MapPageBudget _budget;
        readonly SortedSet<MapPatchKey> _reserved = new();
        readonly HashSet<MapPatchKey> _served = new();
        long _recordsCharged;
        bool _disposed;
        public bool CanObservePageVisits => true;
        public bool CanObserveWork => true;
        public event Action? MetadataInspecting { add => _budget.MetadataInspecting += value; remove => _budget.MetadataInspecting -= value; }
        public event Action? RangeAdding { add => _budget.RangeAdding += value; remove => _budget.RangeAdding -= value; }
        public event Action? PageVisiting { add => _budget.PageVisiting += value; remove => _budget.PageVisiting -= value; }
        public string SnapshotId => _source.SnapshotId;
        public string RootSha256 => _source.RootSha256;
        public int PagesRead => 0;
        public IReadOnlyList<MapPatchKey> ReservedPatchKeys => Array.AsReadOnly(_reserved.ToArray());
        IReadOnlySet<MapPatchKey> IMapAppendOnlyPatchReservations.Reservations => _reserved;
        internal Acquisition(MapEffectiveSurfaceSource source, MapSurfaceScope scope)
        {
            scope.Validate(); _source = source; _scope = scope; _budget = scope.SharedBudget?.Share() ?? new(scope.Limits.MaxPageReads, source: scope.Limits);
        }
        public bool TryGetSurface(string surfaceId, out MapSurfaceRef? surface)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _budget.BeforeMetadata();
            surface = _source.Surfaces.FirstOrDefault(s => s.Id == surfaceId);
            return surface is not null;
        }
        public bool Meets(MapSurfacePatch patch) => _source._bounds.TryGetValue(patch.Key, out var bounds) && _scope.WorldRectangle().Touches(bounds);
        public MapPatchFindResult FindPatches()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var selected = new List<MapPatchKey>();
            try
            {
                var rectangle = _scope.WorldRectangle();
                var paintSearch = new MapPaintSearch(_scope, _source.EffectiveContext);
                string? lastPaint = null;
                MapCellRect? paintCells = null;
                foreach (var entry in _source._bounds)
                {
                    _budget.BeforeMetadata();
                    var surface = _source.Surfaces.Single(s => s.Id == entry.Key.SurfaceId);
                    if ((_scope.DiscoverySurfaces is { } ids && !ids.Contains(surface.Id)) || !_scope.Roles.Contains(surface.Role)) continue;
                    if (surface.Id != lastPaint)
                    {
                        lastPaint = surface.Id;
                        paintCells = paintSearch.Cells(surface);
                    }
                    bool meets = paintCells is { } cells
                        ? cells.Overlaps(MapSurfaceRanges.Rectangle(_source.EffectiveContext.Surfaces.Patches[entry.Key]))
                        : rectangle.Touches(entry.Value);
                    if (!meets) continue;
                    Reserve(entry.Key);
                    selected.Add(entry.Key);
                }
                return new(MapFindStatus.Complete, _scope, SnapshotId, Array.AsReadOnly(selected.Select(Serve).ToArray()), [], [], 0);
            }
            catch (MapSurfaceCapacityException error)
            {
                return new(MapFindStatus.CapacityExceeded, _scope, SnapshotId, [], [], [], 0)
                {
                    Capacity = error.Capacity?.LimitName == WindowRecordsBudget ? error.Capacity : null
                };
            }
        }
        void Reserve(MapPatchKey key)
        {
            if (!_reserved.Contains(key) && DemandDiagnostics.Check(this, "MapEffectiveSurfaceSource.MaxCandidatePatches.1", "MaxCandidatePatches", _reserved.Count, 1, _scope.Limits.MaxCandidatePatches, _reserved.Count >= _scope.Limits.MaxCandidatePatches, CapacityDemandLifetime.Inventory, allowanceSource: _scope.Limits)) throw new MapSurfaceCapacityException();
            _scope.SceneAdmission?.BeforeResource(Scene.MapSceneAcquisition.PatchKey(key));
            _reserved.Add(key);
        }
        public MapPatchRead ReadPatch(MapPatchKey key)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _budget.BeforeMetadata(); Reserve(key);
            return Serve(key);
        }
        MapPatchRead Serve(MapPatchKey key)
        {
            using var admitted = _scope.SceneAdmission?.Enter();
            if (!_served.Contains(key) && _source.EffectiveContext.Surfaces.Patches.TryGetValue(key, out var patch))
            {
                long next = checked(_recordsCharged + patch.Records.Count);
                if (DemandDiagnostics.Check(this, "MapEffectiveSurfaceSource.MaxWindowRecords.1", WindowRecordsBudget, 0,
                    next, MaxWindowRecords, next > MaxWindowRecords, CapacityDemandLifetime.Cumulative))
                    throw new MapSurfaceCapacityException(WindowRecordsBudget, next, MaxWindowRecords);
                _recordsCharged = next;
                _served.Add(key);
            }
            Scene.MapSceneAdmission.Current?.BeforePayload(0);
            MapPatchRead read = _source.ReadPatch(key);
            if (read.Patch is { } payload) _handed.Carry(payload, read.SemanticSha256!);
            return read;
        }
        public bool TryGetIncidentRecords(MapPatchKey acquiredKey, out IReadOnlyList<MapRecordRef>? records)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var incident = new List<MapRecordRef>();
            if (_source._bounds.TryGetValue(acquiredKey, out var bounds))
                foreach (var record in _source._records)
                {
                    _budget.BeforeMetadata();
                    if (record.Record.Anchor != acquiredKey && record.Bounds.Touches(bounds)) incident.Add(record.Record);
                }
            records = Array.AsReadOnly(incident.Distinct().OrderBy(r => r.Anchor).ThenBy(r => r.Id, StringComparer.Ordinal).ToArray());
            return true;
        }
        public IReadOnlyList<MapRecordRef> Over(MapExactRect window)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var over = new List<MapRecordRef>();
            foreach (var record in _source._records)
            {
                _budget.BeforeMetadata();
                if (record.Bounds.Touches(window)) over.Add(record.Record);
            }
            return [.. over.OrderBy(r => r.Anchor).ThenBy(r => r.Id, StringComparer.Ordinal)];
        }
        public void Dispose() => _disposed = true;
    }
}
