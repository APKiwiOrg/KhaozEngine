using System;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_render_diagnostic_kind;
using static KhaozEngine.Native.Interop.khaoz_render_image_kind;

namespace KhaozEngine.Tests.Gpu;

/// <summary>Holds the interior field of a native frame, and the window all five of its readers got, to the managed ones.</summary>
internal static class PairedInteriorCut
{
    const int LaneBytes = 32, SlotBytes = 256, ModelLanes = 1344, CascadeLanes = 96, FaceLanes = 144, HighlightLanes = 160;
    const int HullFlag = 148, PartFlag = 140;

    /// <summary>Returns the queued hulls and the drawn outline parts that the cut applies to.</summary>
    internal static (int Hulls, int Parts) Compare(IGpuDevice device, Scene3D managed, Scene3D native,
        RecordingGpuCommandList trace, InteriorHeightField? field)
    {
        CompareTexels(device, managed, native, field);
        var frame = managed.ManagedFrameUploadBuffer(KHAOZ_RENDER_IMAGE_MODEL_FRAME);
        var expected = trace.Uploads.Single(upload => ReferenceEquals(upload.Buffer, frame)).Data!.AsSpan(ModelLanes, LaneBytes);
        var window = Prepared(native, KHAOZ_RENDER_IMAGE_MODEL_FRAME).AsSpan(ModelLanes, LaneBytes).ToArray();
        Assert.Equal(expected.ToArray(), window);
        Assert.Equal(field is null, window.All(value => value == 0));

        PairedCascadeUploads.Compare(managed, native, trace);
        PairedPointShadowUploads.Compare(managed, native, trace, compareAtlas: false);
        PairedHighlights.CompareHulls(managed, native, trace);
        PairedHighlights.CompareOutlines(device, managed, native, trace);
        foreach (var (kind, lanes) in new[]
            { (KHAOZ_RENDER_DIAGNOSTIC_CASCADE_DEPTH_IMAGE, CascadeLanes), (KHAOZ_RENDER_DIAGNOSTIC_POINT_SHADOW_FACES, FaceLanes) })
        {
            var slots = PairedHighlights.Mask(native, kind);
            if (slots.Length != 0) Assert.Equal(window, slots.AsSpan(lanes, LaneBytes).ToArray());
        }
        return (Cut(KHAOZ_RENDER_IMAGE_SILHOUETTES, HullFlag), Cut(KHAOZ_RENDER_IMAGE_OUTLINE_PARTS, PartFlag));

        int Cut(khaoz_render_image_kind kind, int flag)
        {
            int cut = 0;
            foreach (var slot in Prepared(native, kind).Chunk(SlotBytes))
            {
                bool applies = BitConverter.ToSingle(slot, flag) != 0f;
                Assert.Equal(applies ? window : new byte[LaneBytes], slot.AsSpan(HighlightLanes, LaneBytes).ToArray());
                cut += applies ? 1 : 0;
            }
            return cut;
        }
    }

    internal static void CompareTexels(IGpuDevice device, Scene3D managed, Scene3D native, InteriorHeightField? field)
    {
        byte[] uploaded = OutlineShaderParityReadback.Read(device, managed.ManagedInteriorField, sizeof(uint));
        if (field is null)
        {
            Assert.Equal(new byte[sizeof(uint)], uploaded);
            Assert.False(native.ReadNativeInteriorField([]));
            return;
        }
        var texels = new byte[field.Texels.Length];
        Assert.True(native.ReadNativeInteriorField(texels));
        Assert.True(field.Texels.Span.SequenceEqual(texels), "The native field holds other texels.");
        Assert.True(uploaded.AsSpan().SequenceEqual(texels), "The managed field holds other texels.");
    }

    static byte[] Prepared(Scene3D native, khaoz_render_image_kind kind)
    {
        var bytes = new byte[native.CopyNativePackedImage(kind, [])];
        if (bytes.Length != 0) native.CopyNativePackedImage(kind, bytes);
        return bytes;
    }
}
