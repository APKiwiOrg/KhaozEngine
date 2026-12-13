using System;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.khaoz_tiles_refusal_family;
using static KhaozEngine.Native.Interop.khaoz_tiles_scalar_presence;

namespace KhaozEngine.TileWorld;

internal static class TileNativeRefusal
{
    internal static void ThrowIfFailed(int status, in khaoz_tiles_refusal value)
    {
        using TileStoreHandle? detail = value.detail == 0
            ? null
            : TileStoreHandle.AdoptRefusalDetail(value.detail);
        if (status != 0)
            throw new InvalidOperationException($"Native tiles operation returned {(khaoz_status_code)status}.");
        if (value.present == 0)
            return;
        if (value.present != 1 || value.family != (byte)KHAOZ_TILES_FAMILY_WORLD ||
            value.has_reason != 1 || detail is not null)
            throw new InvalidOperationException("Native tiles returned an unsupported refusal record.");

        var reason = (TileWorldRefusal)value.reason;
        if (!Enum.IsDefined(reason))
            throw new InvalidOperationException("Native tiles returned an unknown world refusal reason.");
        throw new TileWorldException(reason, $"Native tiles refused the world operation ({reason}).")
        {
            Region = Has(value, KHAOZ_TILES_HAS_REGION) ? new RegionCoord(value.rx, value.rz) : null,
            Plane = Has(value, KHAOZ_TILES_HAS_PLANE) ? value.plane : null,
            ObjectId = Has(value, KHAOZ_TILES_HAS_OBJECT_ID) ? value.object_id : null,
        };
    }

    private static bool Has(in khaoz_tiles_refusal value, khaoz_tiles_scalar_presence flag) =>
        (value.scalar_presence & (ulong)flag) != 0;
}
