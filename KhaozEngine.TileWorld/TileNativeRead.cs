using System;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_tiles_admission_reason;
using static KhaozEngine.Native.Interop.khaoz_tiles_identity_kind;
using static KhaozEngine.Native.Interop.khaoz_tiles_operation;

namespace KhaozEngine.TileWorld;

internal unsafe ref struct TileNativeRead
{
    private TilePublication? _publication;
    private readonly TileReadScope _scope;

    internal TileNativeRead(TilePublication publication, TileReadScope scope)
    {
        _publication = publication;
        _scope = scope;
    }

    internal TileNativeRead(TileLiveIssue issue) => Reason = issue;

    internal TileLiveIssue Reason { get; }
    internal readonly ulong Generation => _publication?.Commit.Info.generation ?? 0;
    internal readonly khaoz_tiles_read_context Context => Current.Commit.Context;
    private readonly TilePublication Current => _publication ?? throw new InvalidOperationException("No active tile borrow.");
    private readonly ulong Lease => unchecked((ulong)(nuint)Current.Lease.DangerousGetHandle());
    internal readonly ulong LeaseForTests => Lease;
    internal readonly bool SharesBaselineForTests(TileResidencyJournal journal) => journal.SharesBaselineForTests(Current.Image);

    internal readonly ulong IncludedForTests(RegionCoord key)
    {
        foreach (var pair in Current.Commit.Included.AsSpan())
            if (pair.Key == key) return pair.Serial;
        return 0;
    }

    internal readonly khaoz_tiles_admission_result Admit(khaoz_tiles_operation operation, RegionCoord key = default,
        int plane = 0, byte layers = 0, bool objects = false, bool markers = false)
    {
        bool keyed = _scope.AllResidents || _scope.Keys.AsSpan().Contains(key);
        bool allowed = operation switch
        {
            KHAOZ_TILES_MEMBERSHIP => keyed && (_scope.Header || Current.Image.HasResident(key)),
            KHAOZ_TILES_FIELDS => keyed && (layers & _scope.LayerMask(plane)) == layers &&
                (!objects || _scope.Objects) && (!markers || _scope.Markers),
            KHAOZ_TILES_REGION => keyed && AllFields,
            KHAOZ_TILES_RESIDENTS => _scope.AllResidents,
            KHAOZ_TILES_MANIFEST => AllMetadata,
            KHAOZ_TILES_WORLD_IDENTITY => AllMetadata && AllFields && _scope.AllResidents,
            KHAOZ_TILES_CATALOG or KHAOZ_TILES_CATALOG_IDENTITY => _scope.Catalog,
            _ => false,
        };
        if (!allowed) throw new TileAdmissionException(KHAOZ_TILES_INCOMPLETE_SCOPE);

        var request = new khaoz_tiles_requirement
        {
            byte_size = (uint)sizeof(khaoz_tiles_requirement), abi_version = KHAOZ_NATIVE_ABI_VERSION,
            context = Context, operation = (byte)operation, rx = key.Rx, rz = key.Rz, plane = plane,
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

    private readonly bool AllFields => _scope.Objects && _scope.Markers &&
        _scope.Layers == TileRegionRows.AllLayers && _scope.Plane < 0;
    private readonly bool AllMetadata => _scope.Header && _scope.Clearance && _scope.Foliage;

    internal readonly string ReadIdentity(khaoz_tiles_identity_kind kind)
    {
        if (kind != KHAOZ_TILES_IDENTITY_CATALOGS) Admit(KHAOZ_TILES_WORLD_IDENTITY);
        if (kind != KHAOZ_TILES_IDENTITY_WORLD) Admit(KHAOZ_TILES_CATALOG_IDENTITY);
        return Current.Image.ReadIdentity(Lease, Current.Commit, kind);
    }

    public void Dispose()
    {
        var publication = _publication;
        _publication = null;
        publication?.Lease.DangerousRelease();
    }
}
