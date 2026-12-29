using System;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Native.Interop.khaoz_tiles_admission_reason;
using static KhaozEngine.Native.Interop.khaoz_tiles_operation;

namespace KhaozEngine.Tests.WorldData;

public sealed partial class TileNativeWorldTests
{
    [NativeTheory]
    [InlineData(null)]
    [InlineData(uint.MaxValue)]
    [InlineData((uint)TileWorldRefusal.RegionDirty)]
    [InlineData((uint)TileWorldRefusal.RegionPlaneCountMismatch)]
    public unsafe void TranslatingAFullVersionFieldsRefusalAlwaysReleasesItsDetail(uint? wrongReason)
    {
        var doc = new TileWorldDocument { PlaneCount = 1 };
        doc.GetOrCreateRegion(Home);
        var world = TileNativeWorld.Of(doc);
        try
        {
            using var hold = world.Publish().Hold();
            ulong lease = hold.ProductLease(out var context);
            var request = new khaoz_tiles_requirement
            {
                byte_size = (uint)sizeof(khaoz_tiles_requirement), abi_version = KHAOZ_NATIVE_ABI_VERSION,
                context = context, operation = (byte)KHAOZ_TILES_FIELDS, rx = Home.Rx, rz = Home.Rz,
                plane = doc.PlaneCount, layers = 1,
            };
            khaoz_tiles_admission_result result;
            khaoz_tiles_refusal refusal;
            int status = khaoz_tiles_check_admission(lease, &request, &result, &refusal);
            ulong detail = refusal.detail;
            try
            {
                Assert.Equal((int)KHAOZ_OK, status);
                Assert.Equal(0, result.admitted);
                Assert.NotEqual(0UL, detail);
                if (wrongReason is { } reason)
                {
                    refusal.reason = reason;
                    if (reason != uint.MaxValue) refusal.family = (byte)khaoz_tiles_refusal_family.KHAOZ_TILES_FAMILY_WORLD;
                }
                Translate(status, refusal, wrongReason is not null, request.plane);
                uint required;
                Assert.Equal((int)KHAOZ_ERROR_STALE_HANDLE, khaoz_tiles_read_refusal(detail, null, 0, &required));
            }
            finally
            {
                if (detail != 0) khaoz_tiles_release_refusal(detail);
            }

            request.plane--;
            Assert.Equal((int)KHAOZ_OK, khaoz_tiles_check_admission(lease, &request, &result, &refusal));
            TileNativeRefusal.ThrowIfFailed(0, refusal);
            Assert.Equal(1, result.admitted);
        }
        finally { world.End(); }

        static void Translate(int status, khaoz_tiles_refusal refusal, bool wrongReason, int plane)
        {
            if (wrongReason)
            {
                Assert.Throws<InvalidOperationException>(() => TileNativeRefusal.ThrowIfFailed(status, refusal));
                return;
            }
            var error = Assert.Throws<TileAdmissionException>(() => TileNativeRefusal.ThrowIfFailed(status, refusal));
            Assert.Equal(KHAOZ_TILES_UNCOVERED_FIELD, error.Reason);
            Assert.Equal((Home, plane, "plane"), (error.Region, error.Plane, error.Field));
        }
    }
}
