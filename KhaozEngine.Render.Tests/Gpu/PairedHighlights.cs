using System;
using System.Linq;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_render_diagnostic_kind;
using static KhaozEngine.Native.Interop.khaoz_render_image_kind;

namespace KhaozEngine.Tests.Gpu;

/// <summary>Holds what a native frame packed for its highlights to the last managed upload of the same rows.</summary>
internal static class PairedHighlights
{
    const int SlotBytes = 256, CompositeBytes = 48;

    /// <summary>Returns the slots of the queued hulls. A hull whose mesh is gone keeps old bytes in the managed upload.</summary>
    internal static int CompareHulls(Scene3D managed, Scene3D native, RecordingGpuCommandList trace, params int[] unloaded) =>
        CompareSlots(KHAOZ_RENDER_IMAGE_SILHOUETTES, managed, native, trace, unloaded);

    /// <summary>Returns the drawn parts and groups, after comparing the masks the last group left behind.</summary>
    internal static (int Parts, int Groups) CompareOutlines(IGpuDevice device, Scene3D managed, Scene3D native,
        RecordingGpuCommandList trace)
    {
        int parts = CompareSlots(KHAOZ_RENDER_IMAGE_OUTLINE_PARTS, managed, native, trace);
        var composites = Image(native, KHAOZ_RENDER_IMAGE_OUTLINE_COMPOSITES);
        var buffers = managed.ManagedOutlineCompositeUploadBuffers.ToArray();
        // A buffer belongs to the place of its group among the queued ones, so a group that draws nothing leaves a gap.
        var expected = buffers.SelectMany(buffer => trace.Uploads.Where(upload => ReferenceEquals(upload.Buffer, buffer)))
            .SelectMany(upload => upload.Data!).ToArray();
        Assert.Equal(expected, composites);
        if (parts == 0)
        {
            Assert.All(Masks, mask => Assert.Empty(Mask(native, mask.Kind)));
            return default;
        }
        foreach (var (kind, bytes, of) in Masks)
        {
            var actual = Mask(native, kind);
            if (actual.Length == 0) Assert.True(kind != KHAOZ_RENDER_DIAGNOSTIC_OUTLINE_COVERAGE && AllUnoccluded(composites));
            else Assert.True(OutlineShaderParityReadback.Read(device, of(managed)!, bytes).AsSpan().SequenceEqual(actual), $"{kind} differs");
        }
        return (parts, composites.Length / CompositeBytes);
    }

    static readonly (khaoz_render_diagnostic_kind Kind, int Bytes, Func<Scene3D, IGpuTexture?> Of)[] Masks =
    [
        (KHAOZ_RENDER_DIAGNOSTIC_OUTLINE_COVERAGE, 1, scene => scene.OutlineCoverageForTests(visible: false)),
        (KHAOZ_RENDER_DIAGNOSTIC_OUTLINE_VISIBLE, 4, scene => scene.OutlineCoverageForTests(visible: true)),
        (KHAOZ_RENDER_DIAGNOSTIC_OUTLINE_VISIBLE_DEPTH, 4, scene => scene.OutlineVisibleDepthForTests),
    ];

    static bool AllUnoccluded(byte[] composites) => composites.Chunk(CompositeBytes)
        .All(composite => BitConverter.ToSingle(composite, CompositeBytes - sizeof(float)) == 1f);

    /// <summary>The texels of the last group that nothing in the scene hides.</summary>
    internal static int VisibleTexels(Scene3D native) =>
        MemoryMarshal.Cast<byte, uint>(Mask(native, KHAOZ_RENDER_DIAGNOSTIC_OUTLINE_VISIBLE)).ToArray().Count(texel => texel != 0);

    internal static byte[] Mask(Scene3D native, khaoz_render_diagnostic_kind kind)
    {
        var bytes = new byte[native.CopyNativeRecordedDiagnostics((uint)kind, [])];
        if (bytes.Length != 0) native.CopyNativeRecordedDiagnostics((uint)kind, bytes);
        return bytes;
    }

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
