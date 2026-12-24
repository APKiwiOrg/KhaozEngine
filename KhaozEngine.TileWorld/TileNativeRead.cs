using System;
using System.IO;
using System.Threading;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Native.Interop.khaoz_tiles_admission_reason;
using static KhaozEngine.Native.Interop.khaoz_tiles_identity_kind;
using static KhaozEngine.Native.Interop.khaoz_tiles_operation;

namespace KhaozEngine.TileWorld;

internal sealed class TileBorrowSlot
{
    private long _stamp;
    private TileBorrowSlot? _next;

    // Odd stamps are live. A stale struct copy must never release a slot that has since been reused.
    internal TileBorrowSlot Acquire(out long stamp)
    {
        var slot = this;
        while (true)
        {
            long free = Volatile.Read(ref slot._stamp);
            if ((free & 1) == 0 && free < long.MaxValue - 1 &&
                Interlocked.CompareExchange(ref slot._stamp, free + 1, free) == free)
            {
                stamp = free + 1;
                return slot;
            }
            slot = Volatile.Read(ref slot._next) ?? slot.AddNext();
        }
    }

    private TileBorrowSlot AddNext()
    {
        var next = new TileBorrowSlot();
        return Interlocked.CompareExchange(ref _next, next, null) ?? next;
    }

    internal bool Active(long stamp) => Volatile.Read(ref _stamp) == stamp;
    internal bool TryRelease(long stamp) => Interlocked.CompareExchange(ref _stamp, stamp + 1, stamp) == stamp;
}

internal readonly unsafe ref struct TileNativeRead
{
    private readonly TilePublication? _publication;
    private readonly TileReadScope _scope;
    private readonly TileBorrow _borrow;
    private readonly TileLiveIssue _issue;

    internal TileNativeRead(TilePublication publication, TileReadScope scope, TileBorrow borrow)
    {
        _publication = publication;
        _scope = scope;
        _borrow = borrow;
    }

    internal TileNativeRead(TileLiveIssue issue) => _issue = issue;

    internal TileLiveIssue Reason => _publication is null ? _issue : Current.Image.Issue;
    internal ulong Generation => _publication is null ? 0 : Current.Commit.Info.generation;
    private khaoz_tiles_read_context Context => Current.Commit.Context;
    private TilePublication Current
    {
        get
        {
            if (_publication is null) throw new InvalidOperationException("No active tile borrow.");
            ObjectDisposedException.ThrowIf(!_borrow.Active, typeof(TileNativeRead));
            return _publication;
        }
    }

    private ulong Lease
    {
        get
        {
            _ = Current;
            return _borrow.Token;
        }
    }

    /// <summary>The raw lease and context for one product call. Both are valid only while this full borrow lasts.</summary>
    internal ulong ProductLease(out khaoz_tiles_read_context context)
    {
        context = default;
        ulong lease = Lease;
        // A cached full image can serve a narrower request, so only the requested scope releases the pair.
        if (_scope != TileReadScope.Full) throw new TileAdmissionException(KHAOZ_TILES_INCOMPLETE_SCOPE);
        context = Context;
        return lease;
    }

    /// <summary>Moves this full borrow into a lease that outlives the read. The lease ends it from then on.</summary>
    internal TileRendererLease MoveToRenderer()
    {
        ProductLease(out _);
        try
        {
            return new(_borrow, Current.Commit.Info);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal bool SharesBaselineForTests(TileResidencyJournal journal) => journal.SharesBaselineForTests(Current.Image);
    internal bool SharesPublicationForTests(in TileNativeRead other) => Current == other.Current;
    internal bool SharesLineageForTests(in TileNativeRead other) => Context.expected_lineage == other.Context.expected_lineage;
    internal bool MatchesLineageForTests(ulong lineage) => Context.expected_lineage == lineage;
    internal ulong AdmittedBindingForTests
    {
        get
        {
            var context = Context;
            return _scope.Catalog ? context.expected_binding : 0;
        }
    }

    internal ulong IncludedForTests(RegionCoord key)
    {
        Admit(KHAOZ_TILES_REGION, key);
        foreach (var pair in Current.Commit.Included.AsSpan())
            if (pair.Key == key) return pair.Serial;
        return 0;
    }

    internal TileJournalPair[] AcknowledgedForTests => [.. Current.Commit.Included.AsSpan()];

    internal void CheckCatalogBindingForTests(ulong binding)
    {
        var context = Context;
        if (!_scope.Catalog) throw new TileAdmissionException(KHAOZ_TILES_INCOMPLETE_SCOPE);
        context.expected_binding = binding;
        Check(context, KHAOZ_TILES_CATALOG, default, 0, 0, false, false);
    }

    internal khaoz_tiles_admission_result Admit(khaoz_tiles_operation operation, RegionCoord key = default,
        int plane = 0, byte layers = 0, bool objects = false, bool markers = false)
    {
        var context = Context;
        bool keyed = _scope.AllResidents || _scope.Keys.AsSpan().Contains(key);
        bool allowed = operation switch
        {
            KHAOZ_TILES_MEMBERSHIP => keyed && (_scope.Header || Current.Image.HasResident(key)),
            KHAOZ_TILES_FIELDS or KHAOZ_TILES_REGION => keyed && Current.Image.HasResident(key),
            KHAOZ_TILES_RESIDENTS => _scope.AllResidents,
            KHAOZ_TILES_MANIFEST => AllMetadata,
            KHAOZ_TILES_WORLD_IDENTITY => AllMetadata && AllFields && _scope.AllResidents,
            KHAOZ_TILES_CATALOG or KHAOZ_TILES_CATALOG_IDENTITY => _scope.Catalog,
            _ => false,
        };
        if (!allowed) throw new TileAdmissionException(KHAOZ_TILES_INCOMPLETE_SCOPE);

        // Preserve native refusal details first. A broader publication still needs the request's field limits.
        var result = Check(context, operation, key, plane, layers, objects, markers);
        if (operation == KHAOZ_TILES_REGION && !AllFields)
            throw Uncovered(key, "region");
        if (operation == KHAOZ_TILES_FIELDS)
            RequireFields(key, plane, layers, objects, markers);
        if (!AllFields) result.canonical_valid = 0;
        return result;
    }

    private void RequireFields(RegionCoord key, int plane, byte layers, bool objects, bool markers)
    {
        int missing = layers & ~_scope.LayerMask(plane);
        if (missing != 0)
        {
            string field = (missing & -missing) switch
            {
                1 => "heights", 2 => "underlay", 4 => "overlay", 8 => "overlayShape",
                16 => "overlayRotation", 32 => "settings",
                _ => throw new ArgumentOutOfRangeException(nameof(layers)),
            };
            throw Uncovered(key, field, plane);
        }
        if (objects && !_scope.Objects) throw Uncovered(key, "objects");
        if (markers && !_scope.Markers) throw Uncovered(key, "markers");
    }

    private static TileAdmissionException Uncovered(RegionCoord key, string field, int? plane = null) =>
        new(KHAOZ_TILES_UNCOVERED_FIELD) { Region = key, Field = field, Plane = plane };

    private khaoz_tiles_admission_result Check(khaoz_tiles_read_context context, khaoz_tiles_operation operation,
        RegionCoord key, int plane, byte layers, bool objects, bool markers)
    {
        var request = new khaoz_tiles_requirement
        {
            byte_size = (uint)sizeof(khaoz_tiles_requirement), abi_version = KHAOZ_NATIVE_ABI_VERSION,
            context = context, operation = (byte)operation, rx = key.Rx, rz = key.Rz, plane = plane,
            layers = layers, objects = (byte)(objects ? 1 : 0), markers = (byte)(markers ? 1 : 0),
        };
        khaoz_tiles_admission_result result;
        khaoz_tiles_refusal error;
        int status = khaoz_tiles_check_admission(Lease, &request, &result, &error);
        TileNativeRefusal.ThrowIfFailed(status, error);
        if (result.admitted != 1 || result.generation != Generation)
            throw new TileAdmissionException(KHAOZ_TILES_STALE_BASE);
        return result;
    }

    private bool AllFields => _scope.Objects && _scope.Markers &&
        _scope.Layers == TileRegionRows.AllLayers && _scope.Plane < 0;
    private bool AllMetadata => _scope.Header && _scope.Clearance && _scope.Foliage;

    internal string ReadIdentity(khaoz_tiles_identity_kind kind)
    {
        if (kind != KHAOZ_TILES_IDENTITY_CATALOGS) Admit(KHAOZ_TILES_WORLD_IDENTITY);
        if (kind != KHAOZ_TILES_IDENTITY_WORLD) Admit(KHAOZ_TILES_CATALOG_IDENTITY);
        return Current.Image.ReadIdentity(Lease, Current.Commit, kind);
    }

    internal TileRegion CopyRegion(RegionCoord key)
    {
        Admit(KHAOZ_TILES_REGION, key);
        var coord = new khaoz_tiles_region_coord { rx = key.Rx, rz = key.Rz };
        khaoz_tiles_region_buffers buffers = default;
        khaoz_tiles_region_counts counts;
        khaoz_tiles_refusal error;
        int status = khaoz_tiles_read_region(Lease, coord, &buffers, &counts, &error);
        RequireSizing(status, error, counts.lineage, counts.rows_required);
        var rows = new byte[counts.rows_required];
        fixed (byte* dst = rows)
        {
            buffers = new() { rows = dst, row_capacity = (uint)rows.Length };
            status = khaoz_tiles_read_region(Lease, coord, &buffers, &counts, &error);
            TileNativeRefusal.ThrowIfFailed(status, error);
        }
        var body = TileRegionRows.Decode(rows);
        if (counts.lineage != Context.expected_lineage || counts.rows_written != rows.Length ||
            counts.key.rx != key.Rx || counts.key.rz != key.Rz || key != body.Region.Coord ||
            counts.revision != body.Revision || counts.revision == 0)
            throw new InvalidDataException();
        return body.Region;
    }

    internal TileWorldManifest CopyManifestForTests()
    {
        Admit(KHAOZ_TILES_MANIFEST);
        Admit(KHAOZ_TILES_RESIDENTS);
        khaoz_tiles_manifest_buffers buffers = default;
        khaoz_tiles_manifest_counts counts;
        khaoz_tiles_refusal error;
        int status = khaoz_tiles_copy_manifest(Lease, &buffers, &counts, &error);
        RequireSizing(status, error, counts.lineage, counts.rows_required);
        var rows = new byte[counts.rows_required];
        var loaded = new byte[counts.loaded_required];
        fixed (byte* dst = rows, flags = loaded)
        {
            buffers = new() { rows = dst, row_capacity = (uint)rows.Length, loaded = flags, loaded_capacity = (uint)loaded.Length };
            status = khaoz_tiles_copy_manifest(Lease, &buffers, &counts, &error);
            TileNativeRefusal.ThrowIfFailed(status, error);
        }
        var manifest = TileManifestRows.Decode(rows).Manifest;
        if (counts.lineage != Context.expected_lineage || counts.rows_written != rows.Length ||
            counts.loaded_written != loaded.Length || manifest.Regions.Count != loaded.Length ||
            loaded.AsSpan().ContainsAnyExcept((byte)0, (byte)1))
            throw new InvalidDataException();
        return manifest;
    }

    private void RequireSizing(int status, khaoz_tiles_refusal error, ulong lineage, uint count)
    {
        if (status != (int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY || error.present != 0)
        {
            TileNativeRefusal.ThrowIfFailed(status, error);
            throw new InvalidDataException();
        }
        if (lineage != Context.expected_lineage || count == 0) throw new InvalidDataException();
    }

    internal khaoz_worldstore_change[] ChangesSinceForTests(in TileNativeRead earlier)
    {
        RequireFullComparison();
        earlier.RequireFullComparison();
        if (!SharesLineageForTests(earlier)) throw new TileAdmissionException(KHAOZ_TILES_WRONG_LINEAGE);
        khaoz_worldstore_change_counts counts;
        int status = khaoz_worldstore_read_changes(earlier.Lease, Lease, null, 0, &counts);
        if (status == (int)KHAOZ_OK && counts.required == 0) return [];
        if (status != (int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY) throw new InvalidDataException();
        var changes = new khaoz_worldstore_change[counts.required];
        fixed (khaoz_worldstore_change* rows = changes)
        {
            status = khaoz_worldstore_read_changes(earlier.Lease, Lease, rows, (uint)changes.Length, &counts);
            TileNativeRefusal.ThrowIfFailed(status, default);
        }
        if (counts.written != changes.Length) throw new InvalidDataException();
        return changes;
    }

    private void RequireFullComparison()
    {
        Admit(KHAOZ_TILES_RESIDENTS);
        if (!AllMetadata || !AllFields || !_scope.Catalog)
            throw new TileAdmissionException(KHAOZ_TILES_INCOMPLETE_SCOPE);
    }

    public void Dispose() => _borrow.Release();
}
