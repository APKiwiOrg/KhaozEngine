using System;
using System.Collections.Generic;
using System.Threading;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_tiles_action;
using static KhaozEngine.Native.Interop.khaoz_tiles_admission_reason;

namespace KhaozEngine.TileWorld;

/// <summary>One published copy of a map and the revision of the map that it holds.</summary>
internal sealed class TileMapPublication(khaoz_tiles_publication_info info, ulong revision, TileStoreHandle lease)
{
    private readonly TileSharedLease _lease = new(lease);

    internal khaoz_tiles_publication_info Info { get; } = info;
    internal khaoz_tiles_read_context Context { get; } = TileNativeWriter.ContextOf(info);
    internal ulong Revision { get; } = revision;

    internal void Retire() => _lease.Retire();

    internal bool TryBorrow(out TileMapRead read)
    {
        bool retained = _lease.TryBorrow(out var borrow);
        read = retained ? new(this, borrow) : default;
        return retained;
    }
}

/// <summary>Copies one collision map to native storage when a comparison reads it, and tracks its edits from then on.</summary>
internal sealed class TileMapMirror(TileCollisionMap map) : IDisposable
{
    private readonly record struct Pending(khaoz_tiles_publication_info Info, ulong Revision, TileMapPublication? Previous);

    private readonly object _writer = new();
    // The last edit of each region that no adopted publication holds yet.
    private readonly Dictionary<RegionCoord, ulong> _changed = [];
    private TileNativeWriter? _document;
    private volatile TileMapPublication? _published;
    private Pending? _pending;
    private ulong _revision;
    private bool _disposed, _failCapture, _refusePatch;

    internal TileMirrorGates Gates { get; } = new();

    internal static TileMapRead Read(TileCollisionMap map)
    {
        var mirror = map.NativeMirror ?? map.StartNativeMirror();
        while (mirror._published is { } candidate && candidate.Revision == Volatile.Read(ref mirror._revision))
        {
            mirror.Gates.BeforeBorrow();
            bool retained = candidate.TryBorrow(out var read);
            // Another borrow can keep a retired lease open across the swap.
            if (candidate == mirror._published)
                return retained ? read : throw new ObjectDisposedException(nameof(TileMapPublication));
            read.Dispose();
        }
        return mirror.Refresh();
    }

    /// <summary>Marks a stored region before an edit changes it, so a failure here leaves the map as it was.</summary>
    internal void Record(RegionCoord region)
    {
        if (_disposed) return;
        ulong next = _revision + 1;
        _changed[region] = next;
        Volatile.Write(ref _revision, next);
    }

    /// <summary>Makes room for every mark of a batch, or refuses one that was prepared before the last edit. Marks nothing.</summary>
    internal void Reserve(TileCollisionBatch batch)
    {
        // Edits are not tracked any more once the mirror is disposed, so the revision proves nothing then.
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (batch.Revision != _revision) throw new TileAdmissionException(KHAOZ_TILES_STALE_BASE);
        ReserveChanges(batch.Changes.Length);
    }

    internal void ReserveRecord()
    {
        if (!_disposed) _changed.EnsureCapacity(checked(_changed.Count + 1));
    }

    internal void ReserveChanges(int count)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _changed.EnsureCapacity(checked(_changed.Count + count));
    }

    private TileMapRead Refresh()
    {
        Gates.BeforeWriter();
        lock (_writer)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var current = _pending is null ? _published : AdoptPending();
            if (current is null || current.Revision != _revision) current = Publish(current);
            return current.TryBorrow(out var read) ? read : throw new ObjectDisposedException(nameof(TileMapPublication));
        }
    }

    private TileMapPublication Publish(TileMapPublication? previous)
    {
        _document ??= new();
        Gates.BeforePublish();
        ulong revision = _revision;
        var info = Send(_document, previous);
        // The native head has advanced. Keep the receipt, so a failed adoption never sends the patch again.
        _published = null;
        _pending = new(info, revision, previous);
        return AdoptPending();
    }

    private TileMapPublication AdoptPending()
    {
        var (info, revision, previous) = _pending ?? throw new InvalidOperationException();
        var lease = _document!.Capture(info, previous?.Info.lineage ?? 0, ref _failCapture);
        TileMapPublication publication;
        try
        {
            publication = new(info, revision, lease);
        }
        catch
        {
            lease.Dispose();
            throw;
        }
        _published = publication;
        _pending = null;
        // An edit made after the patch was sent keeps its region for the next one.
        foreach (var (region, edited) in _changed)
            if (edited <= revision) _changed.Remove(region);
        previous?.Retire();
        return publication;
    }

    private unsafe khaoz_tiles_publication_info Send(TileNativeWriter document, TileMapPublication? previous)
    {
        // The live dictionary reuses the slots of removed keys, so only its own enumeration gives the order.
        RegionCoord[] live = [.. map.Regions];
        RegionCoord[] edited = previous is null ? live : [.. _changed.Keys];
        khaoz_tiles_region_coord[] order = Array.ConvertAll(live, Key);
        int stored = 0;
        foreach (var region in edited)
            if (map.HasRegion(region)) stored++;
        var flags = new ushort[(long)stored * map.PlaneCount * TileRegion.TileCount];
        var rows = new khaoz_tiles_map_region[edited.Length];
        fixed (ushort* bits = flags)
        fixed (khaoz_tiles_region_coord* keys = order)
        fixed (khaoz_tiles_map_region* regions = rows)
        {
            int at = 0;
            for (int i = 0; i < rows.Length; i++)
            {
                ref var row = ref rows[i];
                row.key = Key(edited[i]);
                row.action = (byte)KHAOZ_TILES_REMOVE;
                if (map.Block(edited[i]) is not { } block) continue;
                using var held = new TileCollisionFlagsView(block);
                var values = held.Values;
                row.action = (byte)KHAOZ_TILES_UPSERT;
                row.flags = bits + at;
                row.flag_count = (uint)values.Length;
                values.CopyTo(flags.AsSpan(at));
                at += values.Length;
            }
            var from = previous?.Info ?? default;
            var patch = new khaoz_tiles_map_patch
            {
                byte_size = (uint)sizeof(khaoz_tiles_map_patch), abi_version = KHAOZ_NATIVE_ABI_VERSION,
                lineage = from.lineage, expected_base = from.generation + (_refusePatch ? 1UL : 0), plane_count = map.PlaneCount,
                regions = regions, region_count = (uint)rows.Length, order = keys, order_count = (uint)order.Length,
            };
            _refusePatch = false;
            khaoz_tiles_publication_info info;
            khaoz_tiles_refusal refusal;
            int status = khaoz_tiles_patch_collision_map(document.Token, &patch, &info, &refusal);
            TileNativeRefusal.ThrowIfFailed(status, refusal);
            return info;
        }
    }

    private static khaoz_tiles_region_coord Key(RegionCoord region) => new() { rx = region.Rx, rz = region.Rz };

    internal khaoz_tiles_publication_info PendingForTests => _pending?.Info ?? default;
    internal void FailNextCaptureForTests() => _failCapture = true;
    internal void RefuseNextPatchForTests() => _refusePatch = true;

    public void Dispose()
    {
        lock (_writer)
        {
            _disposed = true;
            var current = _published ?? _pending?.Previous;
            _published = null;
            _pending = null;
            _changed.Clear();
            current?.Retire();
            _document?.Dispose();
        }
    }
}
