using System;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.Render3D;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_render_image_kind;

namespace KhaozEngine.Tests.Gpu;

internal static class PairedPointLightUploads
{
    internal static void Compare(Scene3D managed, Scene3D native, RecordingGpuCommandList recording) =>
        Compare(managed, native, recording, comparePreparedLights: true);

    internal static void Compare(Scene3D managed, Scene3D native, RecordingGpuCommandList recording,
        bool comparePreparedLights)
    {
        if (comparePreparedLights)
            CompareImage(managed, native, recording, KHAOZ_RENDER_IMAGE_POINT_LIGHTS);
        CompareImage(managed, native, recording, KHAOZ_RENDER_IMAGE_POINT_CLUSTERS);

        byte[] frame = ReadUpload(managed, recording, KHAOZ_RENDER_IMAGE_MODEL_FRAME);
        byte[] actual = NativeImage(native, KHAOZ_RENDER_IMAGE_MODEL_FRAME, frame.Length);
        CheckBytes("submitted count", frame.AsSpan(116, 4), actual.AsSpan(116, 4));
        CheckBytes("point mirrors", frame.AsSpan(176, 512), actual.AsSpan(176, 512));
        if (comparePreparedLights)
            CheckBytes("point shadow tail", frame.AsSpan(1008, 304), actual.AsSpan(1008, 304));
        CheckBytes("point cluster tail", frame.AsSpan(1312, 32), actual.AsSpan(1312, 32));
    }

    /// <summary>Compares the lights, the image of the water bodies and the words by which a fragment finds its cluster.</summary>
    internal static void CompareWithWater(Scene3D managed, Scene3D native, RecordingGpuCommandList recording) =>
        CompareWithWater(managed, native, recording, comparePreparedLights: true);

    internal static void CompareWithWater(Scene3D managed, Scene3D native, RecordingGpuCommandList recording,
        bool comparePreparedLights)
    {
        CompareImage(managed, native, recording, KHAOZ_RENDER_IMAGE_WATER_VOLUMES);
        Compare(managed, native, recording, comparePreparedLights);
    }

    static byte[] ReadUpload(Scene3D managed, RecordingGpuCommandList recording, khaoz_render_image_kind kind)
    {
        var buffer = Assert.IsAssignableFrom<IGpuBuffer>(managed.ManagedFrameUploadBuffer(kind));
        // The window of the caustics is a second upload to the buffer of the water bodies.
        var matches = recording.Uploads.Where(upload => ReferenceEquals(upload.Buffer, buffer)
            && !(kind == KHAOZ_RENDER_IMAGE_WATER_VOLUMES && upload.Offset == PairedWaterCaustics.WindowOffset)).ToArray();
        if (matches.Length == 0) return [];
        var write = Assert.Single(matches);
        Assert.Equal(0u, write.Offset);
        return Assert.IsType<byte[]>(write.Data);
    }

    static void CompareImage(Scene3D managed, Scene3D native, RecordingGpuCommandList recording, khaoz_render_image_kind kind)
    {
        byte[] expected = ReadUpload(managed, recording, kind);
        CheckBytes(kind.ToString(), expected, NativeImage(native, kind, expected.Length));
    }

    static byte[] NativeImage(Scene3D native, khaoz_render_image_kind kind, int bytes)
    {
        Assert.Equal(bytes, native.CopyNativePackedImage(kind, []));
        byte[] image = new byte[bytes];
        if (bytes != 0) Assert.Equal(bytes, native.CopyNativePackedImage(kind, image));
        return image;
    }

    static void CheckBytes(string image, ReadOnlySpan<byte> expected, ReadOnlySpan<byte> actual)
    {
        int first = expected.CommonPrefixLength(actual);
        Assert.True(first == expected.Length, $"{image} differs at byte {first} of {expected.Length}.");
    }
}
