using System;
using System.Runtime.InteropServices;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.TileWorld;

internal sealed class TileStoreHandle : SafeHandle
{
    private enum Kind { Document, Lease, RefusalDetail, ClearancePlan, ClearanceResult, MapSurface }

    private readonly Kind _kind;

    private TileStoreHandle(ulong token, Kind kind) : base(IntPtr.Zero, ownsHandle: true)
    {
        _kind = kind;
        SetHandle(unchecked((nint)token));
    }

    public override bool IsInvalid => handle == IntPtr.Zero;

    internal static TileStoreHandle AdoptDocument(ulong token) => Adopt(token, Kind.Document);
    internal static TileStoreHandle AdoptLease(ulong token) => Adopt(token, Kind.Lease);
    internal static TileStoreHandle ReserveLease() => new(0, Kind.Lease);
    internal void ReceiveLease(ulong token) => SetHandle(unchecked((nint)token));
    internal static TileStoreHandle AdoptRefusalDetail(ulong token) => Adopt(token, Kind.RefusalDetail);
    internal static TileStoreHandle AdoptClearancePlan(ulong token) => Adopt(token, Kind.ClearancePlan);
    internal static TileStoreHandle AdoptClearanceResult(ulong token) => Adopt(token, Kind.ClearanceResult);
    internal static TileStoreHandle AdoptMapSurface(ulong token) => Adopt(token, Kind.MapSurface);

    private static TileStoreHandle Adopt(ulong token, Kind kind)
    {
        try
        {
            return new TileStoreHandle(token, kind);
        }
        catch
        {
            if (token != 0)
                Release(token, kind);
            throw;
        }
    }

    internal TResult Borrow<TResult>(Func<ulong, TResult> use)
    {
        bool borrowed = false;
        try
        {
            DangerousAddRef(ref borrowed);
            return use(Token);
        }
        finally
        {
            if (borrowed)
                DangerousRelease();
        }
    }

    private ulong Token => unchecked((ulong)(nuint)handle);

    protected override bool ReleaseHandle() => Release(Token, _kind) == 0;

    private static int Release(ulong token, Kind kind) => kind switch
    {
        Kind.Document => khaoz_worldstore_destroy_document(token),
        Kind.Lease => khaoz_worldstore_release_lease(token),
        Kind.RefusalDetail => khaoz_tiles_release_refusal(token),
        Kind.ClearancePlan => khaoz_tiles_release_clearance_plan(token),
        Kind.ClearanceResult => khaoz_tiles_release_clearance_result(token),
        Kind.MapSurface => khaoz_tiles_release_map_surface(token),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };
}
