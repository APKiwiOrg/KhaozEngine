using KhaozEngine.Diagnostics;
using DemandDiagnostics = KhaozEngine.Diagnostics.CapacityDemandDiagnostics;
using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Storage;

/// <summary>One session for discovery, breadth-first record acquisition and bound preflight.</summary>
internal sealed class MapEffectiveAcquisition : IMapWindowReader
{
    readonly IMapSurfaceAcquisitionSession _session;
    readonly MapEffectiveContext _context;
    readonly MapPageBudget _boundBudget;
    readonly MapSurfaceScope _scope;
    readonly MapAcquisitionWork? _work;
    readonly MapAcquiredFacts _facts = new();
    readonly SortedSet<MapPatchKey> _reserved = new();
    readonly MapWindowExpansion _expansion;
    // All slots that a bound needs are read in its own round, so no later one asks for them again.
    readonly HashSet<MapSpaceFootprint> _boundFootprints = new(ReferenceEqualityComparer.Instance);
    readonly HashSet<string> _boundFloors = new(StringComparer.Ordinal);
    string _phase = "";
    readonly string _snapshot, _root;
    int _recordReads;
    bool _unknownIncidents;

    MapEffectiveAcquisition(IMapSurfaceAcquisitionSession session, MapSurfaceScope scope, MapAcquisitionWork? work, MapEffectiveContext context)
    {
        _session = session;
        _context = context;
        _boundBudget = new(scope.Limits.MaxPageReads, source: scope.Limits);
        _scope = scope;
        _work = work;
        _snapshot = session.SnapshotId;
        _root = session.RootSha256;
        _expansion = new(_facts, scope, context, this);
        if (string.IsNullOrWhiteSpace(_snapshot))
            throw new MapDocumentException(MapDocumentRefusal.SchemaValueRequired, "invalid acquisition snapshot")
            { FieldPath = "SnapshotId", ActualSnapshot = _snapshot };
        MapSurfaceStorageLayout.RequireDigest(_root);
    }
    internal static MapScopedAcquisition.Result Run(IMapSurfaceAcquisitionSource source, MapSurfaceScope scope, MapAcquisitionWork? work, MapEffectiveContext context)
    {
        using IMapSurfaceAcquisitionSession session = source.OpenAcquisition(scope);
        var acquisition = new MapEffectiveAcquisition(session, scope, work, context);
        // Each producer value is read once, so the refusal describes the comparison that failed.
        string expectedSnapshot = source.SnapshotId, actualSnapshot = session.SnapshotId;
        bool snapshotDiffers = expectedSnapshot != actualSnapshot;
        string? expectedRoot = snapshotDiffers ? null : source.RootSha256, actualRoot = snapshotDiffers ? null : session.RootSha256;
        if (snapshotDiffers || expectedRoot != actualRoot)
            throw new MapDocumentException(MapDocumentRefusal.AcquisitionContractMismatch, "acquisition session differs from its pinned source")
            {
                FieldPath = snapshotDiffers ? "SnapshotId" : "RootSha256",
                ExpectedSnapshot = snapshotDiffers ? expectedSnapshot : null,
                ActualSnapshot = snapshotDiffers ? actualSnapshot : null,
                ExpectedHash = expectedRoot,
                ActualHash = actualRoot,
            };
        return acquisition.Run();
    }
    MapScopedAcquisition.Result Run()
    {
        using var demandScope = DemandDiagnostics.Enter(this, "MapEffectiveAcquisition");
        _phase = "discovery";
        try
        {
            Discover();
            _phase = "record expansion";
            _expansion.Run();
            return Finish(_facts.Complete ? MapAcquireStatus.Complete : MapAcquireStatus.Incomplete,
                _facts.Complete ? null : _unknownIncidents ? "incomplete incident records" : "incomplete surface acquisition", _facts);
        }
        catch (MapSurfaceCapacityException ex) { return Finish(MapAcquireStatus.CapacityExceeded, ex.Capacity is not null ? _phase + " " + ex.Message : ex.Diagnostic ?? _phase + " capacity exceeded", new()) with { Capacity = ex.Capacity }; }
        catch (MapExactOverflowException) { return Finish(MapAcquireStatus.NotRepresentable, "exact value overflow", new()); }
    }
    MapScopedAcquisition.Result Finish(MapAcquireStatus status, string? detail, MapAcquiredFacts facts) =>
        new(status, detail, facts, _snapshot, _root, _session.PagesRead, _recordReads);

    IReadOnlyList<MapPatchKey> CollectBounds(SortedSet<MapPatchKey> asked)
    {
        var keys = new SortedSet<MapPatchKey>();
        var window = _scope.WorldRectangle();
        foreach (var footprint in _facts.OwnedRecords.OfType<MapSpaceFootprint>().Where(_boundFootprints.Add))
            foreach (int cell in MapFootprintCellRange.Near(_context, footprint, window, _work))
            {
                _boundBudget.BeforeMetadata();
                if (_work is not null) _work.FootprintCellVisits++;
                var bounds = MapEffectiveGeometry.Bounds(MapEffectiveGeometry.CellPolygon(_context, footprint.Lattice, cell));
                if (!window.Touches(bounds)) continue;
                foreach (var bound in new[] { footprint.Lower, footprint.Upper })
                {
                    if (bound.SurfaceId is not { } id) continue;
                    Surface(id);
                    var range = MapEffectiveGeometry.CellRange(_context, id, new(bounds.MinX, bounds.MinZ), new(bounds.MaxX, bounds.MaxZ));
                    Collect(id, range);
                }
            }
        // Incident records can introduce an offsite transformed floor. Support queries still inspect its column, so
        // capture empty slots as evidence rather than treating an undiscovered local key as unloaded.
        foreach (var surface in _facts.Surfaces.Where(s => s.Role == MapSurfaceRole.SupportFloor &&
            _context.Transform(MapPrefabChildKind.Surface, s.Id) is not null && _boundFloors.Add(s.Id)))
        {
            _boundBudget.BeforeMetadata();
            Collect(surface.Id, MapEffectiveGeometry.CellRange(_context, surface.Id,
                new(window.MinX, window.MinZ), new(window.MaxX, window.MaxZ)), knownCoverage: true);
        }
        return Array.AsReadOnly(keys.ToArray());

        void Collect(string id, MapCellRect range, bool knownCoverage = false)
        {
            var slots = MapSurfaceRanges.Slots(range);
            long gross;
            try { gross = checked((slots.MaxXExclusive - slots.MinX) * (slots.MaxZExclusive - slots.MinZ)); }
            catch (OverflowException) { throw new MapSurfaceCapacityException(); }
            if (DemandDiagnostics.Check(this, "MapEffectiveAcquisition.MaxCandidatePatches.1", "MaxCandidatePatches", 0, gross, _scope.Limits.MaxCandidatePatches, gross > _scope.Limits.MaxCandidatePatches, CapacityDemandLifetime.Transient, allowanceSource: _scope.Limits)) throw new MapSurfaceCapacityException(nameof(MapQueryLimits.MaxCandidatePatches), gross, _scope.Limits.MaxCandidatePatches);
            for (long z = slots.MinZ; z < slots.MaxZExclusive; z++)
                for (long x = slots.MinX; x < slots.MaxXExclusive; x++)
                {
                    var key = new MapPatchKey(id, x, z);
                    if (knownCoverage && _facts.IsKnownEmpty(key)) continue;
                    if (!asked.Contains(key)) keys.Add(key);
                    if (DemandDiagnostics.Check(this, "MapEffectiveAcquisition.MaxCandidatePatches.2", "MaxCandidatePatches", asked.Count, keys.Count, _scope.Limits.MaxCandidatePatches, keys.Count > _scope.Limits.MaxCandidatePatches - asked.Count, CapacityDemandLifetime.Inventory, allowanceSource: _scope.Limits)) throw new MapSurfaceCapacityException(nameof(MapQueryLimits.MaxCandidatePatches), (long)keys.Count + asked.Count, _scope.Limits.MaxCandidatePatches);
                }
        }
    }

    void Discover()
    {
        int before = _session.PagesRead;
        MapPatchFindResult found = _session.FindPatches();
        CheckPages(before, found.PagesRead);
        if (found.SnapshotId != _snapshot || found.Scope is null || found.Scope.Digest != _scope.Digest || !Enum.IsDefined(found.Status))
        {
            const string message = "incoherent acquisition discovery snapshot or scope";
            if (found.SnapshotId != _snapshot)
                throw new MapDocumentException(MapDocumentRefusal.AcquisitionSnapshotChanged, message)
                { FieldPath = "SnapshotId", ExpectedSnapshot = _snapshot, ActualSnapshot = found.SnapshotId };
            if (found.Scope is null)
                throw new MapDocumentException(MapDocumentRefusal.SchemaValueRequired, message) { FieldPath = "Scope" };
            if (found.Scope.Digest != _scope.Digest)
                throw new MapDocumentException(MapDocumentRefusal.AcquisitionContractMismatch, message)
                { FieldPath = "Scope.Digest", ExpectedHash = _scope.Digest, ActualHash = found.Scope.Digest };
            throw new MapDocumentException(MapDocumentRefusal.SchemaEnumUnsupported, message)
            { FieldPath = "Status", EnumType = typeof(MapFindStatus), ActualInteger = (long)found.Status };
        }
        foreach (MapPatchKey key in ReservationSnapshot()) _reserved.Add(key);
        if (found.Status == MapFindStatus.CapacityExceeded) throw new MapSurfaceCapacityException(found.Diagnostic, found.Capacity);
        if (found.Status == MapFindStatus.Incomplete) _facts.EndSearchEarly();
        foreach (MapCoveredRange range in found.KnownEmpty)
        {
            Surface(range.SurfaceId);
            _facts.AddEmpty(range);
        }
        foreach (MapPatchRead read in found.Patches)
        {
            if (read.Status != MapPatchStatus.Present || !_reserved.Contains(read.Key))
                throw new MapDocumentException(MapDocumentRefusal.AcquisitionContractMismatch, "unreserved discovery payload")
                { Patch = read.Key, PatchStatus = read.Status, FieldPath = read.Status != MapPatchStatus.Present ? "Patches.Status" : "Patches.Key" };
            Surface(read.Key.SurfaceId);
            _facts.AddRead(read, ownsPayload: true, MapAcquisitionPayloadDigests.Vouched(_session, read));
        }
        foreach (MapPatchRead read in found.Unavailable)
        {
            MapAcquiredFacts.ValidateKey(read.Key);
            if (read.Status is not (MapPatchStatus.Missing or MapPatchStatus.Corrupt or MapPatchStatus.Unloaded) || read.Patch is not null)
                throw new MapDocumentException(read.Status is not (MapPatchStatus.Missing or MapPatchStatus.Corrupt or MapPatchStatus.Unloaded)
                    ? MapDocumentRefusal.SchemaEnumUnsupported : MapDocumentRefusal.AcquisitionContractMismatch,
                    "incoherent unavailable discovery fact")
                {
                    Patch = read.Key,
                    PatchStatus = read.Status,
                    FieldPath = read.Status is not (MapPatchStatus.Missing or MapPatchStatus.Corrupt or MapPatchStatus.Unloaded) ? "Unavailable.Status" : "Unavailable.Patch",
                    EnumType = read.Status is not (MapPatchStatus.Missing or MapPatchStatus.Corrupt or MapPatchStatus.Unloaded) ? typeof(MapPatchStatus) : null,
                    ActualInteger = read.Status is not (MapPatchStatus.Missing or MapPatchStatus.Corrupt or MapPatchStatus.Unloaded) ? (long)read.Status : null,
                };
            Surface(read.Key.SurfaceId);
            if (_reserved.Contains(read.Key)) _facts.AddRead(read);
            else _facts.AddUnavailable("patch", read.Key, read.Status);
        }
        foreach (MapPatchKey key in _reserved)
        {
            if (!_facts.HasRead(key))
            {
                if (!found.KnownEmpty.Any(r => r.SurfaceId == key.SurfaceId && r.Slots.Contains(key.SlotX, key.SlotZ)))
                    throw new MapDocumentException(MapDocumentRefusal.AcquisitionContractMismatch, "reserved discovery key has no fact")
                    { Patch = key, FieldPath = "ReservedPatchKeys" };
                _facts.AddRead(new(key, MapPatchStatus.KnownEmpty, null, null, null, 0));
            }
        }
        ReconcileReservations();
        foreach (MapPatchKey key in _reserved) _expansion.Found(key);
    }
    public void CheckDepth(int depth)
    {
        if (DemandDiagnostics.Check(this, "MapEffectiveAcquisition.MaxRecordDepth.1", "MaxRecordDepth", 0, depth, _scope.Limits.MaxRecordDepth, depth > _scope.Limits.MaxRecordDepth, CapacityDemandLifetime.Transient, allowanceSource: _scope.Limits)) throw new MapSurfaceCapacityException(nameof(MapQueryLimits.MaxRecordDepth), depth, _scope.Limits.MaxRecordDepth);
    }
    public IReadOnlyList<MapRecordRef>? Incidents(MapPatchKey key)
    {
        bool known = _session.TryGetIncidentRecords(key, out IReadOnlyList<MapRecordRef>? incidents);
        if (known != incidents is not null)
            throw new MapDocumentException(known ? MapDocumentRefusal.SchemaValueRequired : MapDocumentRefusal.AcquisitionContractMismatch,
                known ? "known incidents have no record list" : "unknown incidents carry records")
            { Patch = key, FieldPath = "IncidentRecords", ActualCount = incidents?.Count };
        if (!known)
        {
            _unknownIncidents = true;
            _facts.AddUnavailable("patch", key, MapPatchStatus.Unloaded);
        }
        ReconcileReservations();
        return incidents?.ToArray();
    }
    public IReadOnlyList<MapPatchKey> Bounds(IReadOnlySet<MapPatchKey> forLines)
    {
        _phase = "bound slots";
        return CollectBounds(forLines.Count == 0 ? _reserved : new SortedSet<MapPatchKey>(_reserved.Except(forLines)));
    }
    public IReadOnlyList<MapRecordRef> Over() => (_session as IMapPlacedSession)?.Over(_scope.WorldRectangle()) ?? [];
    public bool Meets(MapSurfacePatch patch) => _session is IMapPlacedSession placed ? placed.Meets(patch)
        : MapSurfaceRanges.Meets(_scope.WorldRectangle(), Surface(patch.Key.SurfaceId).Frame, patch);
    public void Read(MapPatchKey key, bool recordAnchor)
    {
        if (!_reserved.Contains(key) && DemandDiagnostics.Check(this, "MapEffectiveAcquisition.MaxCandidatePatches.3", "MaxCandidatePatches", _reserved.Count, 1, _scope.Limits.MaxCandidatePatches, _reserved.Count >= _scope.Limits.MaxCandidatePatches, CapacityDemandLifetime.Inventory, allowanceSource: _scope.Limits)) throw new MapSurfaceCapacityException(nameof(MapQueryLimits.MaxCandidatePatches), (long)_reserved.Count + 1, _scope.Limits.MaxCandidatePatches);
        if (recordAnchor && DemandDiagnostics.Check(this, "MapEffectiveAcquisition.MaxRecordReads.1", "MaxRecordReads", _recordReads, 1, _scope.Limits.MaxRecordReads, _recordReads >= _scope.Limits.MaxRecordReads, CapacityDemandLifetime.Cumulative, allowanceSource: _scope.Limits)) throw new MapSurfaceCapacityException(nameof(MapQueryLimits.MaxRecordReads), (long)_recordReads + 1, _scope.Limits.MaxRecordReads);
        Surface(key.SurfaceId);
        MapPatchKey? added = _reserved.Add(key) ? key : null;
        int before = _session.PagesRead;
        if (recordAnchor) _recordReads++;
        MapPatchRead read = _session.ReadPatch(key);
        CheckPages(before, read.PagesRead);
        ReconcileReservations(added);
        if (read.Key != key) throw new MapDocumentException(MapDocumentRefusal.AcquisitionContractMismatch, "acquisition returned a different patch key")
        { Patch = read.Key, ExpectedPatch = key, FieldPath = "ReadPatch.Key" };
        _facts.AddRead(read, ownsPayload: true, MapAcquisitionPayloadDigests.Vouched(_session, read));
    }
    public MapSurfaceRef Surface(string id)
    {
        for (string? next = id; next is not null && !_facts.TrySurface(next, out _);)
        {
            MapSurfaceRef found = Look(next);
            _facts.AddSurface(found);
            ReconcileReservations();
            next = found.PaintTargetSurfaceId;
        }
        // AddSurface just captured this exact id in the same owned dictionary.
        return _facts.TrySurface(id, out MapSurfaceRef? captured) ? captured! : throw new InvalidOperationException("surface capture failed");
    }
    public MapSurfaceRef Look(string id)
    {
        bool declared = _session.TryGetSurface(id, out MapSurfaceRef? found);
        if (!declared || found is null || found.Id != id)
            throw new MapDocumentException(!declared ? MapDocumentRefusal.ReferenceMissing
                : found is null ? MapDocumentRefusal.SchemaValueRequired : MapDocumentRefusal.AuthoredValueMismatch,
                "required surface is undeclared: " + id)
            { SurfaceId = id, FieldPath = declared && found is not null ? "Surface.Id" : "Surface", ActualText = found?.Id };
        return found;
    }
    MapPatchKey[] ReservationSnapshot()
    {
        MapPatchKey[] snapshot = MapAcquisitionReservations.Copy(_session);
        foreach (MapPatchKey key in snapshot) MapAcquiredFacts.ValidateKey(key);
        if (ReservationCapacityExceeded(snapshot.Length) || !snapshot.SequenceEqual(snapshot.Distinct().OrderBy(k => k)))
            throw new MapDocumentException(snapshot.Length > _scope.Limits.MaxCandidatePatches
                ? MapDocumentRefusal.WorkCapacityExceeded : MapDocumentRefusal.OrderInvalid, "incoherent acquisition reservations")
            {
                FieldPath = "ReservedPatchKeys",
                ActualCount = snapshot.Length,
                Budget = snapshot.Length > _scope.Limits.MaxCandidatePatches ? "MaxCandidatePatches" : null,
                Limit = snapshot.Length > _scope.Limits.MaxCandidatePatches ? _scope.Limits.MaxCandidatePatches : null,
            };
        return snapshot;
    }
    bool ReservationCapacityExceeded(int count) =>
        DemandDiagnostics.Check(this, "MapEffectiveAcquisition.MaxCandidatePatches.4", "MaxCandidatePatches", 0, count,
            _scope.Limits.MaxCandidatePatches, count > _scope.Limits.MaxCandidatePatches, CapacityDemandLifetime.Inventory, allowanceSource: _scope.Limits);

    bool ReservationsMatch(MapPatchKey? added)
    {
        int count = _reserved.Count;
        if (count <= _scope.Limits.MaxCandidatePatches && MapAcquisitionReservations.MatchesDelta(_session, count, added, _work))
            return !ReservationCapacityExceeded(count);
        return ReservationSnapshot().SequenceEqual(_reserved);
    }

    void ReconcileReservations(MapPatchKey? added = null)
    {
        // Each producer value is read once, so the refusal describes the comparison that failed.
        string snapshot = _session.SnapshotId;
        bool snapshotDiffers = snapshot != _snapshot;
        string? root = snapshotDiffers ? null : _session.RootSha256;
        bool rootDiffers = !snapshotDiffers && root != _root;
        if (snapshotDiffers || rootDiffers || !ReservationsMatch(added))
            throw new MapDocumentException(MapDocumentRefusal.AcquisitionSnapshotChanged, "acquisition changed its pinned facts or reservations")
            {
                FieldPath = snapshotDiffers ? "SnapshotId" : rootDiffers ? "RootSha256" : "ReservedPatchKeys",
                ExpectedSnapshot = snapshotDiffers ? _snapshot : null,
                ActualSnapshot = snapshotDiffers ? snapshot : null,
                ExpectedHash = rootDiffers ? _root : null,
                ActualHash = rootDiffers ? root : null,
            };
    }
    void CheckPages(int before, int delta)
    {
        const string Message = "incoherent acquisition page observations";
        // A negative delta needs no session read, so a faulty getter cannot replace this refusal.
        if (delta < 0)
            throw new MapDocumentException(MapDocumentRefusal.ValueOutsideRange, Message) { FieldPath = "PagesRead", ActualInteger = delta, MinimumInteger = 0 };
        int pages = _session.PagesRead;
        if (pages < before)
            throw new MapDocumentException(MapDocumentRefusal.AcquisitionContractMismatch, Message)
            { FieldPath = "PagesRead", ActualInteger = pages, PreviousInteger = before, MinimumInteger = before };
        if (pages - before != delta)
            throw new MapDocumentException(MapDocumentRefusal.AcquisitionContractMismatch, Message)
            { FieldPath = "PagesRead", ActualCount = delta, ExpectedCount = (long)pages - before };
    }
}
