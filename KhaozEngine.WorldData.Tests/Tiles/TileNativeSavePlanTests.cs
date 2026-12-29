using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Native.Interop.khaoz_tiles_file_data_kind;

namespace KhaozEngine.Tests.WorldData;

public sealed unsafe class TileNativeSavePlanTests
{
    [NativeTheory]
    [InlineData(TileWorldSaveOutcome.Saved)]
    [InlineData(TileWorldSaveOutcome.Refused)]
    [InlineData(TileWorldSaveOutcome.Uncertain)]
    public void Managed_bridge_releases_its_token_after_each_commit_reply(TileWorldSaveOutcome outcome)
    {
        using var world = new TileFormatParityTests.ManifestFile("""{"formatVersion":1,"id":"world"}"""u8.ToArray());
        string path = world.Directory;
        using var lease = TileSaveLock.Acquire(path, create: false);
        using var capture = TileManifestCapture.Read(path, path);
        var snapshot = capture.Open(null, trackSaveState: true).SavedManifest!;
        var handle = snapshot.File!;
        ulong token = handle.Borrow(value => value);
        delegate* unmanaged[Cdecl]<ulong, khaoz_tiles_save_reply*, int> commit = outcome switch
        {
            TileWorldSaveOutcome.Saved => &SavedReply,
            TileWorldSaveOutcome.Refused => &RefusedReply,
            _ => &LostReply,
        };
        try
        {
            var receipt = new TileNativeVersionSave.PlanReceipt(lease, handle, (nint)commit,
                new(default, null), new(default, null), new Dictionary<RegionCoord, string>());
            using (receipt)
            {
                Assert.Equal(outcome, receipt.Commit());
                uint size;
                Assert.Equal((int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY,
                    khaoz_tiles_file_data(token, (uint)KHAOZ_TILES_FILE_MANIFEST_ROWS, null, 0, &size));
            }
            Assert.Equal((int)KHAOZ_ERROR_STALE_HANDLE, khaoz_tiles_release_file(token));
        }
        finally
        {
            handle.Dispose();
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int SavedReply(ulong _, khaoz_tiles_save_reply* reply)
    {
        reply->outcome = (uint)TileWorldSaveOutcome.Saved;
        return (int)KHAOZ_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int RefusedReply(ulong _, khaoz_tiles_save_reply* reply)
    {
        reply->outcome = (uint)TileWorldSaveOutcome.Refused;
        return (int)KHAOZ_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int LostReply(ulong _, khaoz_tiles_save_reply* reply) => (int)KHAOZ_ERROR_INVALID_ARGUMENT;
}
