using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using KhaozEngine.MapDoc.Identity;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Storage;

/// <summary>Detached facts built before publication. Consumer access never returns owned mutable lists.</summary>
internal sealed class MapAcquiredFacts
{
    // A value-key dictionary avoids the sorted collection's boxed-key comparisons during refusal preflight,
    // and the place it keeps for each read lets a record row name its patch in four bytes.
    readonly OrderedDictionary<MapPatchKey, MapPatchRead> _reads = new();
    readonly SortedDictionary<string, MapSurfaceRef> _surfaces = new(StringComparer.Ordinal);
    readonly Dictionary<string, RecordRow> _recordIds = new(StringComparer.Ordinal);
    readonly HashSet<MapCoveredRange> _empty = new();
    readonly HashSet<MapUnavailable> _unavailable = new();
    internal (int Reads, int RecordIds, int Empty, int Unavailable) CapacitiesForTests =>
        (_reads.EnsureCapacity(0), _recordIds.EnsureCapacity(0), _empty.EnsureCapacity(0), _unavailable.EnsureCapacity(0));
    // The complement of the index marks a record that lies in a read patch and that the window does not hold.
    readonly record struct RecordRow(int Read, int Index)
    {
        internal bool Held => Index >= 0;
        internal int Place => Held ? Index : ~Index;
    }
    readonly HashSet<MapPatchKey> _aside = new();
    int _held;
    [ThreadStatic] static long t_recordSteps;
    internal static long ThreadRecordSteps => t_recordSteps;
    long _readBytes, _recordBytes, _emptyBytes, _unavailableBytes;
    bool _searchEndedEarly;
    internal long ContainerBytes => checked((Unsafe.SizeOf<MapPatchKey>() + 32L) * _reads.EnsureCapacity(0) +
        (Unsafe.SizeOf<string>() + Unsafe.SizeOf<RecordRow>() + 24L) * _recordIds.EnsureCapacity(0) + 32L * (_empty.EnsureCapacity(0) + _unavailable.EnsureCapacity(0)) +
        32L * _aside.EnsureCapacity(0) + 64L * _reads.Count + _surfaces.Values.Sum(s => 192L + 8L * (s.IndoorSpan?.DomainTags.Count ?? 0)));

    internal IEnumerable<MapPatchRead> Reads => _reads.Values.OrderBy(r => r.Key);
    internal IEnumerable<MapSurfaceRef> Surfaces => _surfaces.Values;
    internal IEnumerable<KeyValuePair<MapPatchKey, string>> Present => Reads.Where(r => r.Status == MapPatchStatus.Present)
        .Select(r => new KeyValuePair<MapPatchKey, string>(r.Key, r.SemanticSha256!));
    internal IEnumerable<MapCoveredRange> KnownEmpty => _empty.OrderBy(r => r.SurfaceId, StringComparer.Ordinal)
        .ThenBy(r => r.Slots.MinZ).ThenBy(r => r.Slots.MinX).ThenBy(r => r.Slots.MaxZExclusive).ThenBy(r => r.Slots.MaxXExclusive);
    internal IEnumerable<MapUnavailable> Unavailable => _unavailable.OrderBy(r => r.Key).ThenBy(r => r.What, StringComparer.Ordinal).ThenBy(r => r.Status);
    internal int SurfaceCount => _surfaces.Count;
    internal int RecordCount => _held;
    internal IEnumerable<MapRecordRef> Records => _recordIds.Where(row => row.Value.Held).Select(row => new MapRecordRef(row.Key, _reads.GetAt(row.Value.Read).Key))
        .OrderBy(r => r.Anchor).ThenBy(r => r.Id, StringComparer.Ordinal);
    internal bool Complete => _unavailable.Count == 0 && !_searchEndedEarly;
    /// <summary>Keeps the word of a source that did not find everything, also when it names nothing that is unavailable.</summary>
    internal void EndSearchEarly() => _searchEndedEarly = true;
    internal bool IsKnownEmpty(MapPatchKey key) => _empty.Any(r => r.SurfaceId == key.SurfaceId && r.Slots.Contains(key.SlotX, key.SlotZ));
    internal bool HasRead(MapPatchKey key) => _reads.ContainsKey(key);
    internal bool TrySurface(string id, out MapSurfaceRef? surface) => _surfaces.TryGetValue(id, out surface);

    internal void AddSurface(MapSurfaceRef surface)
    {
        if (surface is null || string.IsNullOrWhiteSpace(surface.Id) || surface.Frame is null ||
            !Enum.IsDefined(surface.Role) || !Enum.IsDefined(surface.PresencePolicy))
            throw new MapDocumentException(surface is null || string.IsNullOrWhiteSpace(surface.Id) || surface.Frame is null
                ? MapDocumentRefusal.SchemaValueRequired : MapDocumentRefusal.SchemaEnumUnsupported, "invalid acquired surface metadata")
            {
                SurfaceId = surface?.Id,
                FieldPath = surface is null ? "surface" : string.IsNullOrWhiteSpace(surface.Id) ? nameof(surface.Id)
                    : surface.Frame is null ? nameof(surface.Frame) : !Enum.IsDefined(surface.Role) ? nameof(surface.Role) : nameof(surface.PresencePolicy),
                EnumType = surface is not null && !string.IsNullOrWhiteSpace(surface.Id) && surface.Frame is not null
                    ? !Enum.IsDefined(surface.Role) ? typeof(MapSurfaceRole) : typeof(MapPresencePolicy) : null,
                ActualInteger = surface is not null && !string.IsNullOrWhiteSpace(surface.Id) && surface.Frame is not null
                    ? !Enum.IsDefined(surface.Role) ? (long)surface.Role : (long)surface.PresencePolicy : null,
            };
        _ = surface.Frame.WorldXz(MapLatticeAddress.Corner(0, 0));
        MapSceneAdmission.Current?.ReserveBytes(checked(192L + 8L * (surface.IndoorSpan?.DomainTags.Count ?? 0)));
        _surfaces.Add(surface.Id, CopySurface(surface));
    }
    internal static MapSurfaceRef CopySurface(MapSurfaceRef surface) => surface with
    {
        IndoorSpan = surface.IndoorSpan is { } span ? span with { DomainTags = Array.AsReadOnly(span.DomainTags.ToArray()) } : null,
    };
    /// <summary>Takes one read in. <paramref name="digest"/> is that of exactly this payload object, from its engine owner.</summary>
    internal void AddRead(MapPatchRead read, bool ownsPayload = false, string? digest = null, bool holdsRecords = false)
    {
        ValidateKey(read.Key);
        if (!Enum.IsDefined(read.Status) || read.PagesRead < 0 || _reads.ContainsKey(read.Key))
            throw new MapDocumentException(!Enum.IsDefined(read.Status) ? MapDocumentRefusal.SchemaEnumUnsupported
                : read.PagesRead < 0 ? MapDocumentRefusal.ValueOutsideRange : MapDocumentRefusal.IdentityDuplicate,
                "incoherent acquired patch result")
            {
                Patch = read.Key,
                PatchStatus = read.Status,
                FieldPath = !Enum.IsDefined(read.Status) ? nameof(read.Status) : read.PagesRead < 0 ? nameof(read.PagesRead) : nameof(read.Key),
                EnumType = !Enum.IsDefined(read.Status) ? typeof(MapPatchStatus) : null,
                ActualInteger = !Enum.IsDefined(read.Status) ? (long)read.Status : read.PagesRead < 0 ? read.PagesRead : null,
                MinimumInteger = Enum.IsDefined(read.Status) && read.PagesRead < 0 ? 0 : null,
            };
        var workspace = MapSceneAdmission.Current?.PreparationScope?.WorkspaceOwner;
        if (workspace is not null) MapPreparationCollections.Ordered(_reads, workspace, ref _readBytes);
        MapSceneAdmission.Current?.ReserveBytes(64);
        if (read.Status == MapPatchStatus.Present)
        {
            if (read.Patch is not null && read.Patch.Key == read.Key) digest ??= MapSurfaceSemantics.PatchDigest(read.Patch);
            if (read.Patch is null || read.Patch.Key != read.Key || digest != read.SemanticSha256)
                throw new MapDocumentException(read.Patch is null ? MapDocumentRefusal.SchemaValueRequired
                    : read.Patch.Key != read.Key ? MapDocumentRefusal.AuthoredValueMismatch : MapDocumentRefusal.DigestMismatch,
                    "incoherent acquired patch key or semantic digest")
                {
                    Patch = read.Patch is not null && read.Patch.Key != read.Key ? read.Patch.Key : read.Key,
                    PatchStatus = read.Status,
                    ExpectedPatch = read.Patch is not null && read.Patch.Key != read.Key ? read.Key : null,
                    FieldPath = read.Patch is null ? nameof(read.Patch) : read.Patch.Key != read.Key ? "Patch.Key" : nameof(read.SemanticSha256),
                    ExpectedHash = read.Patch is not null && read.Patch.Key == read.Key ? read.SemanticSha256 : null,
                    ActualHash = read.Patch is not null && read.Patch.Key == read.Key ? digest : null,
                };
            var payload = read.Patch;
            read = read with { Patch = payload.Clone() };
            if (ownsPayload) payload.PreparationOwnership?.Dispose();
            for (int i = 0; i < read.Patch.Records.Count; i++)
            {
                MapTopologyRecord record = read.Patch.Records[i];
                if (workspace is not null) MapPreparationCollections.Dictionary(_recordIds, workspace, ref _recordBytes);
                if (!_recordIds.TryAdd(record.Id, new(_reads.Count, holdsRecords ? i : ~i)))
                    throw new MapDocumentException(MapDocumentRefusal.IdentityDuplicate, "duplicate acquired record id")
                    { RecordId = record.Id, Patch = read.Key, FieldPath = nameof(record.Id) };
            }
        }
        else if (read.Patch is not null) throw new MapDocumentException(MapDocumentRefusal.AcquisitionContractMismatch, "unavailable patch carries a payload")
        { Patch = read.Key, PatchStatus = read.Status, FieldPath = nameof(read.Patch) };
        _reads.Add(read.Key, read);
        if (holdsRecords) _held += read.Patch?.Records.Count ?? 0;
        if (read.Status == MapPatchStatus.KnownEmpty) AddEmpty(new(read.Key.SurfaceId, MapSurfaceAcquisitionRead.KeyRange(read.Key)));
        else if (read.Status != MapPatchStatus.Present) AddUnavailable("patch", read.Key, read.Status);
    }
    internal void AddEmpty(MapCoveredRange range)
    {
        if (range is null || string.IsNullOrWhiteSpace(range.SurfaceId))
            throw new MapDocumentException(MapDocumentRefusal.SchemaValueRequired, "invalid acquired empty range")
            { SurfaceId = range?.SurfaceId, FieldPath = range is null ? "range" : nameof(range.SurfaceId) };
        MapSurfacePages.ValidateRect(range.Slots);
        if (!_empty.Contains(range) && MapSceneAdmission.Current?.PreparationScope is { } scope)
            MapPreparationCollections.Set(_empty, scope.WorkspaceOwner, ref _emptyBytes, 32);
        _empty.Add(range);
    }
    internal void AddUnavailable(string what, MapPatchKey key, MapPatchStatus status)
    {
        var value = new MapUnavailable(what, key, status);
        if (!_unavailable.Contains(value) && MapSceneAdmission.Current?.PreparationScope is { } scope)
            MapPreparationCollections.Set(_unavailable, scope.WorkspaceOwner, ref _unavailableBytes, 32);
        _unavailable.Add(value);
    }
    internal static void ValidateKey(MapPatchKey key)
    {
        if (string.IsNullOrWhiteSpace(key.SurfaceId))
            throw new MapDocumentException(MapDocumentRefusal.SchemaValueRequired, "invalid acquired patch key")
            { Patch = key, SurfaceId = key.SurfaceId, FieldPath = nameof(key.SurfaceId) };
    }
    internal MapPatchStatus Status(MapPatchKey key) => _reads.TryGetValue(key, out MapPatchRead? read) ? read.Status : MapPatchStatus.Unloaded;
    internal MapSurfacePatch? OwnedPatch(MapPatchKey key) => _reads.TryGetValue(key, out MapPatchRead? read) ? read.Patch : null;
    internal bool HasRecord(MapRecordRef reference) => TryRecord(reference, out _, out _);
    /// <summary>Takes a record of a read patch into the window, once. False when the window holds it already.</summary>
    internal bool Give(MapRecordRef reference)
    {
        var row = _recordIds[reference.Id];
        if (row.Held) return false;
        _recordIds[reference.Id] = row with { Index = row.Place };
        _held++;
        return true;
    }
    internal void GiveAll(MapPatchKey key)
    {
        foreach (MapTopologyRecord record in OwnedPatch(key)!.Records) Give(new(record.Id, key));
    }
    /// <summary>A record of a read patch, also when the window does not hold it.</summary>
    internal MapTopologyRecord? Stored(MapRecordRef reference) =>
        _reads.TryGetValue(reference.Anchor, out var read) && _recordIds.TryGetValue(reference.Id, out var row) && ReferenceEquals(_reads.GetAt(row.Read).Value, read)
            ? read.Patch!.Records[row.Place] : null;
    /// <summary>Marks a patch that the window does not meet. It was read for a record, for heights or for a bound.</summary>
    internal void SetAside(MapPatchKey key, bool aside)
    {
        if (aside) _aside.Add(key);
        else _aside.Remove(key);
    }
    internal bool IsAside(MapPatchKey key) => _aside.Contains(key);

    // Injects the invalid enum after snapshot admission so coverage's defensive validation is reachable.
    internal void InjectInvalidSpaceKindForTests(MapRecordRef reference, MapSpaceKind kind)
    {
        var records = OwnedPatch(reference.Anchor)!.Records;
        int index = _recordIds[reference.Id].Place;
        records[index] = ((MapSpaceDoc)records[index]) with { Kind = kind };
    }
    internal IEnumerable<MapTopologyRecord> OwnedRecords => Reads.SelectMany(r => HeldRecords(r.Key));
    internal IEnumerable<MapTopologyRecord> HeldRecords(MapPatchKey key) => OwnedPatch(key)?.Records.Where(r => _recordIds[r.Id].Held) ?? [];

    internal MapPatchRead CopyPatch(MapPatchKey key) => _reads.TryGetValue(key, out MapPatchRead? read) &&
        read.Status is MapPatchStatus.Present or MapPatchStatus.KnownEmpty
        ? read with { Patch = read.Patch?.Clone(), PagesRead = 0 }
        : new(key, MapPatchStatus.Unloaded, null, null, "not acquired", 0);
    internal bool CopyRecord(MapRecordRef reference, out MapTopologyRecord? record, out MapPatchStatus status)
    {
        if (!TryRecord(reference, out record, out status)) return false;
        var patch = OwnedPatch(reference.Anchor)!;
        // Preserve the patch clone's existing capacity checks under preparation admission.
        record = MapSceneAdmission.Current is null
            ? patch.CopyTopologyRecord(record!)
            : patch.Clone().Records[_recordIds[reference.Id].Index];
        return true;
    }
    internal bool TryRecord(MapRecordRef reference, out MapTopologyRecord? record, out MapPatchStatus status)
    {
        ArgumentNullException.ThrowIfNull(reference);
        _reads.TryGetValue(reference.Anchor, out var read);
        status = read?.Status ?? MapPatchStatus.Unloaded;
        record = null;
        if (read?.Patch is { } patch && reference.Id is { } id)
        {
            t_recordSteps++;
            if (_recordIds.TryGetValue(id, out var row) && ReferenceEquals(_reads.GetAt(row.Read).Value, read))
            {
                if (!row.Held)
                {
                    status = MapPatchStatus.Unloaded;
                    return false;
                }
                record = patch.Records[row.Index];
                return true;
            }
        }
        if (status == MapPatchStatus.Present) status = MapPatchStatus.Missing;
        return false;
    }
    internal MapTopologyRecord? RecordById(string id)
    {
        t_recordSteps++;
        return id is not null && _recordIds.TryGetValue(id, out var row) && row.Held
            ? _reads.GetAt(row.Read).Value.Patch!.Records[row.Index] : null;
    }
    internal IEnumerable<MapTopologyRecord> CopyRecords(MapPatchKey key) => OwnedPatch(key) is { } patch
        ? Array.AsReadOnly(patch.Clone().Records.Where(r => _recordIds[r.Id].Held).OrderBy(r => r.Id, StringComparer.Ordinal).ToArray())
        : Array.Empty<MapTopologyRecord>();
}
