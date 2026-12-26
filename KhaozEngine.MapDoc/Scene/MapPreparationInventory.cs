using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

namespace KhaozEngine.MapDoc.Scene;

/// <summary>Unique shared allocation receipts per attempt, with selected obligations in every borrowing view.</summary>
internal sealed class MapPreparationInventory : IDisposable
{
    static readonly ConditionalWeakTable<MapSceneAdmission, Registry> Registries = new();
    sealed class Shared(List<IDisposable> pieces, Func<HashSet<object>, bool, long> rootBytes,
        Action<Func<long, IDisposable>>? transferResident)
    {
        internal readonly List<IDisposable> Pieces = pieces;
        internal Func<HashSet<object>, bool, long>? RootBytes = rootBytes;
        internal Action<Func<long, IDisposable>>? TransferResident = transferResident;
        internal int Owners = 1;
        internal long Bytes;
    }
    readonly Shared _shared;
    bool _disposed;
    internal long Bytes => _shared.Bytes;
    /// <summary>Physical root ownership, including controls outside the borrowing view's reachable bytes.</summary>
    internal long RootInventoryBytes(HashSet<object> seen) => RootInventoryBytes(seen, false);
    internal long RootInventoryBytes(HashSet<object> seen, bool excludeResident)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return seen.Add(_shared) ? _shared.RootBytes!(seen, excludeResident) : 0;
    }
    internal void TransferResidentOwnership(Func<long, IDisposable> retain)
    {
        if (_shared.TransferResident is not { } transfer)
            throw new InvalidOperationException("The preparation inventory has no transferable resident owner.");
        transfer(retain);
    }
    internal static MapPreparationInventory Own(long bytes, Func<HashSet<object>, long> rootBytes, params IDisposable?[] pieces)
    {
        var owned = new List<IDisposable>(pieces.Length);
        foreach (var piece in pieces) if (piece is not null) owned.Add(piece);
        return new(owned, bytes, (seen, _) => rootBytes(seen));
    }
    // A frozen arena has one fixed set of identities. Its registry dies with that arena's last lease,
    // keeping directory high-water storage out of the long-lived source inventory registry.
    internal static MapPreparationInventory AcquireIsolated(MapSceneAdmission admission,
        IEnumerable<(object Identity, long Bytes)> inventory, MapPreparationReservation workspace) =>
        new Registry(admission).Acquire(inventory, workspace, null, workspace, false, false);
    MapPreparationInventory(List<IDisposable> pieces, long bytes, Func<HashSet<object>, bool, long> rootBytes,
        Action<Func<long, IDisposable>>? transferResident = null) =>
        _shared = new(pieces, rootBytes, transferResident) { Bytes = bytes };
    MapPreparationInventory(Shared shared) => _shared = shared;
    internal static MapPreparationInventory Acquire(MapSceneAdmission admission,
        IEnumerable<(object Identity, long Bytes)> inventory, MapPreparationReservation? workspace = null,
        MapPreparationReservation? ownership = null, MapPreparationReservation? windowOwner = null, bool admitWorkspace = false, bool alreadyResident = false) =>
        Registries.GetValue(admission, static a => new(a)).Acquire(inventory, workspace, ownership, windowOwner, admitWorkspace, alreadyResident);
    internal static (long Logical, long Build)? InventoryForTests(MapSceneAdmission admission, object identity) =>
        Registries.TryGetValue(admission, out var registry) ? registry.InventoryForTests(identity) : null;
    internal MapPreparationInventory Retain()
    {
        lock (_shared.Pieces)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            checked { _shared.Owners++; }
            return new(_shared);
        }
    }
    internal void Release() => Dispose();
    public void Dispose()
    {
        lock (_shared.Pieces)
        {
            if (_disposed) return; _disposed = true;
            if (--_shared.Owners != 0) return;
            foreach (var piece in _shared.Pieces) piece.Dispose();
            _shared.Pieces.Clear();
            _shared.RootBytes = null;
            _shared.TransferResident = null;
        }
    }
    sealed class Registry(MapSceneAdmission admission)
    {
        readonly object _gate = new();
        readonly Dictionary<object, Entry> _entries = new(ReferenceEqualityComparer.Instance);
        internal (long Logical, long Build)? InventoryForTests(object identity)
        {
            lock (_gate)
                return _entries.TryGetValue(identity, out var entry) ? (entry.Reservation.Bytes, entry.Reservation.IndependentBytes) : null;
        }
        internal MapPreparationInventory Acquire(IEnumerable<(object Identity, long Bytes)> inventory, MapPreparationReservation? workspace,
            MapPreparationReservation? ownership, MapPreparationReservation? windowOwner, bool admitWorkspace, bool alreadyResident)
        {
            lock (_gate)
            {
                var parts = inventory.DistinctBy(i => i.Identity, ReferenceEqualityComparer.Instance).ToArray();
                var leases = new List<IDisposable>();
                var receipts = new MapPreparationReservation[parts.Length];
                IDisposable?[]? resident = null;
                try
                {
                    long newBytes = parts.Where(p => !_entries.ContainsKey(p.Identity)).Sum(p => p.Bytes);
                    if (!alreadyResident && ownership is null && (workspace is null || admitWorkspace) &&
                        admission.ResidentOwners is { } owners)
                    {
                        for (int index = 0; index < parts.Length; index++)
                        {
                            var part = parts[index];
                            if (_entries.ContainsKey(part.Identity) || owners.Borrow(part.Identity, part.Bytes) is not { } borrowed)
                                continue;
                            (resident ??= new IDisposable?[parts.Length])[index] = borrowed;
                            newBytes -= part.Bytes;
                        }
                    }
                    if (admitWorkspace) workspace!.Reserve(newBytes);
                    if (workspace is not null && newBytes > workspace.Bytes)
                        throw new InvalidOperationException("Decoded inventory exceeds its admitted owned reservation.");
                    if (ownership is not null && newBytes != ownership.Bytes)
                        throw new InvalidOperationException("Shared inventory must adopt exactly its precharged owned allocation.");
                    object window = windowOwner?.WindowIdentity ?? admission.WindowIdentity;
                    for (int index = 0; index < parts.Length; index++)
                    {
                        var part = parts[index];
                        bool created = false;
                        if (!_entries.TryGetValue(part.Identity, out var entry))
                        {
                            MapPreparationReservation retained;
                            if (resident?[index] is { } borrowed)
                            {
                                using var logical = workspace?.WorkspaceInSameWindow() ?? admission.Workspace();
                                logical.Reserve(part.Bytes, alreadyResident: true);
                                retained = logical.Transfer(part.Bytes);
                                retained.OwnResident(borrowed);
                                resident[index] = null;
                            }
                            else if (ownership is not null) retained = ownership.SplitRetained(part.Bytes);
                            else if (workspace is not null) retained = workspace.Transfer(part.Bytes);
                            else
                            {
                                using var reserve = admission.Workspace(); reserve.Reserve(part.Bytes, alreadyResident);
                                retained = reserve.Transfer(part.Bytes);
                            }
                            if (alreadyResident) retained.MarkAlreadyResident();
                            entry = new(retained, window);
                            _entries.Add(part.Identity, entry);
                            created = true;
                        }
                        IDisposable? reference;
                        try { reference = entry.Attribution.Acquire(entry.Reservation.Bytes, window); }
                        catch
                        {
                            if (created) { _entries.Remove(part.Identity); entry.Reservation.Dispose(); }
                            throw;
                        }
                        entry.Owners++;
                        receipts[index] = entry.Reservation;
                        leases.Add(new PieceLease(() =>
                        {
                            lock (_gate)
                            {
                                reference?.Dispose();
                                if (--entry.Owners == 0) { entry.Reservation.Dispose(); _entries.Remove(part.Identity); }
                            }
                        }));
                    }
                    return new(leases, parts.Sum(p => p.Bytes),
                        (seen, excludeResident) => parts.Select((part, index) => seen.Add(part.Identity)
                            ? excludeResident ? receipts[index].IndependentBytes : part.Bytes : 0).Sum(),
                        retain =>
                        {
                            lock (_gate)
                                for (int index = 0; index < receipts.Length; index++)
                                    receipts[index].TransferResidentOwnership(parts[index].Identity, retain);
                        });
                }
                catch { foreach (var lease in leases) lease.Dispose(); throw; }
                finally
                {
                    if (resident is not null)
                        foreach (var borrowed in resident) borrowed?.Dispose();
                }
            }
        }
    }
    sealed class Entry(MapPreparationReservation reservation, object origin)
    {
        internal MapPreparationReservation Reservation => reservation;
        internal int Owners;
        internal readonly MapPreparationWindowAttribution Attribution = new(origin);
    }
    sealed class PieceLease(Action release) : IDisposable
    {
        bool _disposed;
        public void Dispose() { if (_disposed) return; _disposed = true; release(); }
    }
}
