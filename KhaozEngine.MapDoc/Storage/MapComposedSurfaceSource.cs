using KhaozEngine.Diagnostics;
using KhaozEngine.Primitives;
using DemandDiagnostics = KhaozEngine.Diagnostics.CapacityDemandDiagnostics;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Storage;

/// <summary>Composes generated resource edges with the caller's pinned native producer.</summary>
internal sealed partial class MapComposedSurfaceSource : IMapSurfaceAcquisitionSource, IMapEffectiveSurfaceContext
{
    readonly IMapSurfaceSource _native;
    internal bool SupportsSceneAdmission => Scene.MapSceneAdmission.Supports(_native);
    readonly MapEffectiveSurfaceSource _generated;
    readonly string _nativeSnapshot, _nativeRoot;
    readonly IReadOnlyDictionary<string, MapEffectiveTransform?> _nativePoses;
    internal int PoseCapacityForTests => ((Dictionary<string, MapEffectiveTransform?>)_nativePoses).EnsureCapacity(0);
    internal IMapSurfaceSource Native => _native;
    internal MapEffectiveSurfaceSource Generated => _generated;
    internal Scene.MapPreparationReservation? PreparationOwnership { get; }
    internal long IndexBytes => checked(128L + MapSurfaceSourcePreparation.DictionaryBytes(_nativePoses));
    public MapEffectiveContext EffectiveContext { get; }
    public string SnapshotId { get; }
    public string RootSha256 => EffectiveContext.Digest;
    public IReadOnlyList<MapSurfaceRef> Surfaces => Array.AsReadOnly(EffectiveContext.Surfaces.Refs.Select(MapAcquiredFacts.CopySurface).ToArray());

    internal MapComposedSurfaceSource(MapEffectiveContext context, IMapSurfaceSource native)
    {
        using var preparation = Scene.MapSceneAdmission.Current?.BeginPreparation();
        Scene.MapSceneAdmission.Current?.ReserveBytes(checked(128L + 64L * context.Surfaces.Refs.Count));
        MapSurfaceSourcePreparation.BeforeDictionary<string, MapEffectiveTransform?>(native.Surfaces.Count);
        EffectiveContext = context;
        _native = native;
        _nativeSnapshot = native.SnapshotId;
        _nativeRoot = native.RootSha256;
        _nativePoses = native.Surfaces.ToDictionary(s => s.Id,
            s => context.Transform(MapPrefabChildKind.Surface, s.Id)?.Transform, StringComparer.Ordinal);
        var owned = context.Surfaces.Refs.Where(s => !_nativePoses.ContainsKey(s.Id)).Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        _generated = new(context, owned);
        SnapshotId = "composed:" + MapCanonical.HashHex(w =>
        {
            w.WriteStartArray(); w.WriteStringValue(context.Digest); w.WriteStringValue(_nativeSnapshot);
            w.WriteStringValue(_nativeRoot); w.WriteEndArray();
        });
        PreparationOwnership = preparation?.Complete(checked(IndexBytes + _generated.IndexBytes));
    }
    public MapPatchRead ReadPatch(MapPatchKey key) => _nativePoses.ContainsKey(key.SurfaceId) ? _native.ReadPatch(key) : _generated.ReadPatch(key);
    public MapPatchFindResult FindPatches(MapSurfaceScope scope)
    {
        using var session = OpenAcquisition(scope);
        return session.FindPatches();
    }
    public IMapSurfaceAcquisitionSession OpenAcquisition(MapSurfaceScope scope) => new Acquisition(this, scope);

    sealed partial class Acquisition : IMapSurfacePageVisitSession, IMapSurfaceWorkSession, IMapAppendOnlyPatchReservations,
        IMapDigestedPayloadSession, IMapPlacedSession
    {
        sealed record Part(IMapSurfaceAcquisitionSession Session, IReadOnlySet<string> Ids, MapSurfaceScope Scope);
        readonly MapComposedSurfaceSource _source;
        readonly MapSurfaceScope _scope;
        readonly List<Part> _parts = new();
        readonly SortedSet<MapPatchKey> _reserved = new();
        int _pageVisits;
        bool _disposed;
        public bool CanObservePageVisits { get; private set; } = true;
        public event Action? PageVisiting;
        public string SnapshotId => _source.SnapshotId;
        public string RootSha256 => _source.RootSha256;
        public int PagesRead => _parts.Sum(p => p.Session.PagesRead);
        public IReadOnlyList<MapPatchKey> ReservedPatchKeys => Array.AsReadOnly(_reserved.ToArray());
        IReadOnlySet<MapPatchKey> IMapAppendOnlyPatchReservations.Reservations => _reserved;

        internal Acquisition(MapComposedSurfaceSource source, MapSurfaceScope scope)
        {
            _source = source; _scope = scope;
            _workLimit = MapPageBudget.Ceiling(scope.Limits.MaxPageReads);
            var groups = source._nativePoses.GroupBy(p => p.Value).ToArray();
            var budget = scope.SharedBudget ?? new MapPageBudget(scope.Limits.MaxPageReads, source: scope.Limits);
            bool generated = source._generated.Surfaces.Count != 0;
            try
            {
                if (groups.Length != 0 && source._native is not IMapSurfaceAcquisitionSource)
                    throw new MapDocumentException(MapDocumentRefusal.AcquisitionUnsupported, "surface source does not support bounded scoped acquisition")
                    { SourceType = source._native.GetType() };
                var paintSearch = new MapPaintSearch(scope, source.EffectiveContext);
                foreach (var group in groups)
                {
                    var request = NativeScope(scope, group.Key);
                    var ids = group.Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
                    var discovery = scope.DiscoverySurfaces is { } selected
                        ? ids.Where(selected.Contains).ToHashSet(StringComparer.Ordinal) : ids;
                    var session = ((IMapSurfaceAcquisitionSource)source._native).OpenAcquisition(request with { SharedBudget = budget, DiscoverySurfaces = discovery, PaintSearch = paintSearch });
                    // Each producer value is read once, so the refusal describes the comparison that failed.
                    string snapshot = session.SnapshotId;
                    bool snapshotDiffers = snapshot != source._nativeSnapshot;
                    string? root = snapshotDiffers ? null : session.RootSha256;
                    if (snapshotDiffers || root != source._nativeRoot)
                    {
                        var refusal = new MapDocumentException(MapDocumentRefusal.AcquisitionContractMismatch, "native producer differs from its pinned composition")
                        {
                            FieldPath = snapshotDiffers ? "SnapshotId" : "RootSha256",
                            ExpectedSnapshot = snapshotDiffers ? source._nativeSnapshot : null,
                            ActualSnapshot = snapshotDiffers ? snapshot : null,
                            ExpectedHash = snapshotDiffers ? null : source._nativeRoot,
                            ActualHash = root,
                        };
                        session.Dispose();
                        throw refusal;
                    }
                    _parts.Add(new(session, ids, request));
                    // Several parts share one ceiling only while every native session reports its work before doing it.
                    _unobservable = Unobservable(session, pages: groups.Length > 1, work: groups.Length > 1 || generated);
                    if (_unobservable is not null) break;
                }
                int pageOpaque = 0, workOpaque = 0;
                foreach (var part in _parts) Observe(part.Session, ref pageOpaque, ref workOpaque);
                CanObservePageVisits = pageOpaque == 0;
                CanObserveWork = workOpaque == 0;
                // One legacy session already owns a whole-call allowance. Reserve it conservatively. Multiple
                // unobservable native sessions cannot be composed safely, so refuse before traversing any of them.
                if (pageOpaque != 0) _pageVisits = scope.Limits.MaxPageReads;
                if (workOpaque != 0) _metadata = _ranges = _workLimit;
                if (pageOpaque > 1) _unobservable ??= Unobservable(_parts[0].Session, pages: true, work: false);
                if (generated)
                {
                    var session = source._generated.OpenAcquisition(scope with { SharedBudget = budget });
                    _parts.Add(new(session, source._generated.Surfaces.Select(s => s.Id).ToHashSet(StringComparer.Ordinal), scope));
                    Observe(session, ref pageOpaque, ref workOpaque);
                }
            }
            catch { Dispose(); throw; }
        }
        public bool Meets(MapSurfacePatch patch)
        {
            var part = Owner(patch.Key.SurfaceId)!;
            return part.Session is IMapPlacedSession placed ? placed.Meets(patch)
                : MapSurfaceRanges.Meets(part.Scope.WorldRectangle(), _source.EffectiveContext.Surface(patch.Key.SurfaceId).Frame, patch);
        }
        public IReadOnlyList<MapRecordRef> Over(MapExactRect window)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_unobservable is not null) throw new MapSurfaceCapacityException(_unobservable);
            return [.. _parts.Where(p => p.Session is IMapPlacedSession).SelectMany(p => ((IMapPlacedSession)p.Session).Over(window).Where(r => p.Ids.Contains(r.Anchor.SurfaceId)))];
        }
        Part? Owner(string id) => _parts.FirstOrDefault(p => p.Ids.Contains(id));
        public bool TryGetSurface(string id, out MapSurfaceRef? surface)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            surface = null;
            if (_unobservable is not null) throw new MapSurfaceCapacityException(_unobservable);
            return Owner(id)?.Session.TryGetSurface(id, out surface) == true;
        }
        public MapPatchFindResult FindPatches()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            int before = PagesRead;
            var patches = new List<MapPatchRead>(); var empty = new List<MapCoveredRange>(); var unavailable = new List<MapPatchRead>();
            bool complete = true;
            try
            {
                if (_unobservable is not null) throw new MapSurfaceCapacityException(_unobservable);
                foreach (var part in _parts)
                {
                    var found = part.Session.FindPatches();
                    if (found.Status == MapFindStatus.CapacityExceeded) throw new MapSurfaceCapacityException(found.Diagnostic, found.Capacity);
                    complete &= found.Status == MapFindStatus.Complete;
                    foreach (var key in part.Session.ReservedPatchKeys.Where(k => part.Ids.Contains(k.SurfaceId))) Reserve(key);
                    patches.AddRange(found.Patches.Where(p => part.Ids.Contains(p.Key.SurfaceId)));
                    empty.AddRange(found.KnownEmpty.Where(r => part.Ids.Contains(r.SurfaceId)));
                    unavailable.AddRange(found.Unavailable.Where(r => part.Ids.Contains(r.Key.SurfaceId)));
                }
                return new(complete && unavailable.Count == 0 ? MapFindStatus.Complete : MapFindStatus.Incomplete,
                    _scope, SnapshotId, patches.AsReadOnly(), empty.AsReadOnly(), unavailable.AsReadOnly(), PagesRead - before);
            }
            catch (MapSurfaceCapacityException ex)
            {
                return new(MapFindStatus.CapacityExceeded, _scope, SnapshotId, [], [], [], PagesRead - before)
                { Diagnostic = ex.Capacity?.Message ?? ex.Diagnostic, Capacity = ex.Capacity };
            }
        }
        void Reserve(MapPatchKey key)
        {
            if (!_reserved.Contains(key) && DemandDiagnostics.Check(this, "MapComposedSurfaceSource.MaxCandidatePatches.1", "MaxCandidatePatches", _reserved.Count, 1, _scope.Limits.MaxCandidatePatches, _reserved.Count >= _scope.Limits.MaxCandidatePatches, CapacityDemandLifetime.Inventory, allowanceSource: _scope.Limits))
                throw new MapSurfaceCapacityException(nameof(MapQueryLimits.MaxCandidatePatches), (long)_reserved.Count + 1, _scope.Limits.MaxCandidatePatches);
            _reserved.Add(key);
        }
        public MapPatchRead ReadPatch(MapPatchKey key)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_unobservable is not null) throw new MapSurfaceCapacityException(_unobservable);
            Reserve(key);
            int before = PagesRead;
            var part = Owner(key.SurfaceId) ?? throw new MapDocumentException(MapDocumentRefusal.ReferenceMissing, "required surface is undeclared: " + key.SurfaceId)
            { SurfaceId = key.SurfaceId, Patch = key, FieldPath = nameof(key.SurfaceId) };
            var read = part.Session.ReadPatch(key);
            return read with { PagesRead = PagesRead - before };
        }
        public string? TakeDigest(MapSurfacePatch payload)
        {
            foreach (var part in _parts)
                if (part.Session is IMapDigestedPayloadSession engine && engine.TakeDigest(payload) is { } digest) return digest;
            return null;
        }
        public bool TryGetIncidentRecords(MapPatchKey key, out IReadOnlyList<MapRecordRef>? records)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_unobservable is not null) throw new MapSurfaceCapacityException(_unobservable);
            var owner = Owner(key.SurfaceId);
            records = null;
            return owner?.Session.TryGetIncidentRecords(key, out records) == true;
        }
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var part in _parts)
            {
                Release(part.Session);
                part.Session.Dispose();
            }
        }
    }

    /// <summary>The window that the search opens over a native surface which stands under <paramref name="pose"/>.</summary>
    internal static MapSurfaceScope NativeScope(MapSurfaceScope scope, MapEffectiveTransform? pose) => pose is { } stands ? LocalScope(scope, stands) : scope;

    /// <summary>How far beside a window the search can find a patch of one floor, in metres of the world. On a floor with a pose half of the longer side of the window comes on top, because the search takes the box of the turned window.</summary>
    internal static double Reach(double cellMetres, double scale, double farthestCell)
    {
        // MapSurfaceRanges.Cells looks up to two cells beside the window, which is less than three to the side of a turned floor.
        double cell = cellMetres * scale;
        // LocalScope takes the window to the nearest float and one further. In both directions of a turned floor that is less than four steps,
        // and a step is at most 2^-23 of the number. The metre covers the doubles of a pose. Without a pose farthestCell is 0.
        return Math.Max(1, 4 * farthestCell * cell / (1 << 23)) + 3 * cell;
    }

    /// <summary>The largest cell number of a patch.</summary>
    internal static double Farthest(MapCellRect cells) => new[] { cells.MinX, cells.MinZ, cells.MaxXExclusive, cells.MaxZExclusive }.Max(c => Math.Abs((double)c));

    static MapSurfaceScope LocalScope(MapSurfaceScope scope, MapEffectiveTransform pose)
    {
        var (min, max) = LocalBounds(scope.WorldRectangle().Corners(), pose);
        return new(WorldFrame.Origin, min, max, null, null, scope.Roles, scope.SpaceIds, scope.Limits) { SceneAdmission = scope.SceneAdmission };
    }

    internal static MapExactRect LocalRectangle(IEnumerable<MapExactXz> corners, MapEffectiveTransform pose,
        MapEffectiveTransform? from = null)
    {
        var (min, max) = LocalBounds(corners, pose, from);
        return new(MapExactValue.FromSingle(min.X), MapExactValue.FromSingle(min.Y),
            MapExactValue.FromSingle(max.X), MapExactValue.FromSingle(max.Y));
    }

    static (Vector2 Min, Vector2 Max) LocalBounds(IEnumerable<MapExactXz> corners, MapEffectiveTransform pose,
        MapEffectiveTransform? from = null)
    {
        var (sin, cos) = MapYawMath.SinCos(pose.YawRadians);
        var (fromSin, fromCos) = from is { } previous ? MapYawMath.SinCos(previous.YawRadians) : (0.0, 1.0);
        var points = corners.Select(p =>
        {
            double x = p.X.ToDouble(), z = p.Z.ToDouble();
            if (from is { } placed)
            {
                x *= placed.Scale;
                z *= placed.Scale;
                (x, z) = (placed.X + fromCos * x + fromSin * z, placed.Z - fromSin * x + fromCos * z);
            }
            x -= pose.X;
            z -= pose.Z;
            return ((cos * x - sin * z) / pose.Scale, (sin * x + cos * z) / pose.Scale);
        }).ToArray();
        // Frozen vertices can move by half a tick.
        double halo = 1.0 / MapResourceTransform.Quantum / pose.Scale;
        float Lower(double value) => FloatUlp.Down((float)(value - halo));
        float Upper(double value) => FloatUlp.Up((float)(value + halo));
        return (new(Lower(points.Min(p => p.Item1)), Lower(points.Min(p => p.Item2))),
            new(Upper(points.Max(p => p.Item1)), Upper(points.Max(p => p.Item2))));
    }
}
