using System;
using System.Linq;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_render_image_kind;

namespace KhaozEngine.Tests.Gpu;

/// <summary>Holds what a native frame packed for its highlights to the last managed upload of the same rows.</summary>
internal static class PairedHighlights
{
    const int SlotBytes = 256;

    /// <summary>Returns the slots of the queued hulls. A hull whose mesh is gone keeps old bytes in the managed upload.</summary>
    internal static int CompareHulls(Scene3D managed, Scene3D native, RecordingGpuCommandList trace, params int[] unloaded) =>
        CompareSlots(KHAOZ_RENDER_IMAGE_SILHOUETTES, managed, native, trace, unloaded);

    static int CompareSlots(khaoz_render_image_kind kind, Scene3D managed, Scene3D native, RecordingGpuCommandList trace,
        params int[] unread)
    {
        var actual = Image(native, kind);
        var buffer = managed.ManagedFrameUploadBuffer(kind);
        var uploads = trace.Uploads.Where(upload => buffer is not null && ReferenceEquals(upload.Buffer, buffer)).ToArray();
        int count = actual.Length / SlotBytes;
        if (count == unread.Length)
        {
            Assert.Empty(uploads);
            return count;
        }
        byte[] expected = uploads[^1].Data!;
        for (int slot = 0; slot < count; slot++)
            if (!unread.Contains(slot))
                Assert.True(Slot(expected, slot).SequenceEqual(Slot(actual, slot)), $"{kind} slot {slot} of {count} differs");
        return count;

        static ReadOnlySpan<byte> Slot(byte[] slots, int index) => slots.AsSpan(index * SlotBytes, SlotBytes);
    }

    static byte[] Image(Scene3D native, khaoz_render_image_kind kind)
    {
        var bytes = new byte[native.CopyNativePackedImage(kind, [])];
        Assert.Equal(bytes.Length, native.CopyNativePackedImage(kind, bytes));
        return bytes;
    }
}
