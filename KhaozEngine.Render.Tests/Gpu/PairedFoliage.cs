using System;
using System.Linq;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_render_diagnostic_kind;
using static KhaozEngine.Native.Interop.khaoz_render_image_kind;

namespace KhaozEngine.Tests.Gpu;

/// <summary>Holds the uniform slots, the anchors and the draws of native foliage to the ones managed recorded.</summary>
internal static class PairedFoliage
{
    /// <summary>Returns the patches native drew, in their order.</summary>
    internal static khaoz_render_foliage_call[] Compare(Scene3D managed, Scene3D native, RecordingGpuCommandList trace)
    {
        CompareSlots(managed, native, trace);
        CompareAnchors(managed, native, trace);
        var calls = MemoryMarshal.Cast<byte, khaoz_render_foliage_call>(Recorded(native, KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_CALLS)).ToArray();
        var patches = managed.FoliageDrawsForTests();
        // The cascades are drawn before the opaque pass.
        var draws = PairedFoliageShadows.Plants(managed, trace).Skip(managed.FoliageShadowDrawCalls).Select(plants => plants.Draw).ToArray();
        Assert.Equal(patches.Count, draws.Length);
        Assert.Equal(patches.Zip(draws, (patch, draw) => (patch.Batch, patch.Patch, draw.InstanceStart, draw.InstanceCount,
                draw.ElementCount, draw.Sets[1].DynamicOffset, patch.Opaque)),
            calls.Select(call => (call.batch_key, call.patch, call.first_instance, call.instance_count, call.index_count,
                call.slot_offset, call.opaque != 0)));
        return calls;
    }

    /// <summary>Returns how many batches both told where they stand.</summary>
    internal static int CompareAnchors(Scene3D managed, Scene3D native, RecordingGpuCommandList trace)
    {
        var recorded = Recorded(native, KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_ANCHORS);
        Assert.Equal(trace.Uploads.Where(upload => managed.HoldsFoliageAnchorForTests(upload.Buffer)).SelectMany(upload => upload.Data!), recorded);
        return recorded.Length / 256;
    }

    static void CompareSlots(Scene3D managed, Scene3D native, RecordingGpuCommandList trace)
    {
        var buffer = managed.ManagedFrameUploadBuffer(KHAOZ_RENDER_IMAGE_FOLIAGE_SLOTS);
        var uploaded = trace.Uploads.Where(upload => buffer is not null && ReferenceEquals(upload.Buffer, buffer))
            .SelectMany(upload => upload.Data!).ToArray();
        var recorded = Recorded(native, KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_SLOTS);
        Assert.Equal(uploaded.Length, recorded.Length);
        // Past the submissions of the frame both hold bytes that no draw reads.
        int used = Math.Min(recorded.Length, native.CopyNativePackedImage(KHAOZ_RENDER_IMAGE_FOLIAGE_SLOTS, []));
        Assert.Equal(uploaded[..used], recorded[..used]);
    }

    internal static byte[] Recorded(Scene3D native, khaoz_render_diagnostic_kind kind)
    {
        var bytes = new byte[native.CopyNativeRecordedDiagnostics((uint)kind, [])];
        Assert.Equal(bytes.Length, native.CopyNativeRecordedDiagnostics((uint)kind, bytes));
        return bytes;
    }
}
